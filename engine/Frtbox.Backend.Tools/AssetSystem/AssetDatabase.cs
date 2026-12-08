using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Frtbox.Assets.Paths;
using Frtbox.Assets.Redirects;
using Frtbox.Backend.FileSystem;
using Calls = Frtbox.Backend.Tools.Bindings.AssetSystem.ManagedCall;

namespace Frtbox.Backend.Tools.AssetSystem;

// Main thread only, except the file watchers, which queue what they see for RunFrame.
internal static class AssetDatabase
{
	internal sealed class Root
	{
		public string Name { get; init; }
		public string FullPath { get; init; }
		public FileSystemWatcher Watcher { get; set; }
		public bool Mounted { get; set; }
	}

	static readonly List<Root> roots = [];
	static readonly List<AssetFile> assets = [];
	static readonly Dictionary<string, AssetFile> byAbsolutePath = new( StringComparer.OrdinalIgnoreCase );
	static readonly ConcurrentQueue<(WatcherChangeTypes Change, string Path)> changes = new();
	static AssetRoots resolver;
	static AssetRedirectTable redirects = AssetRedirectTable.Empty;
	static Dictionary<AssetFile, List<AssetFile>> referencing;
	static int epoch;

	// While a bulk add runs, the files its listing found are taken to exist (AssetFile.SourceExists): describing each asked the disk twice, and nothing else runs on the main thread meanwhile
	static int listing, listings;
	internal static int Listing => System.Threading.Volatile.Read( ref listing );

	public static bool Started { get; private set; }
	public static IReadOnlyList<AssetFile> All => assets;
	public static int ContentChangeEpoch => epoch;
	public static int RootCount => roots.Count( x => x.Mounted );

	static string GameFolder => Core.Platform.GameFolder;

	// Needs Qt (the types load their icons) and the editor's image search paths.
	public static void Start()
	{
		if ( Started ) return;
		Started = true;

		AssetTypes.LoadEngineTypes( Path.Combine( GameFolder, "bin", "assettypes.txt" ) );

		var redirectFile = Path.Combine( GameFolder, "core", AssetRedirectTable.CoreFile );
		if ( File.Exists( redirectFile ) )
		{
			try { redirects = AssetRedirectTable.Load( redirectFile ); }
			catch ( Exception e ) when ( e is IOException or AssetRedirectException or System.Text.Json.JsonException ) { Runtime.Log( $"asset system: {redirectFile}: {e.Message}" ); }
		}

		foreach ( var type in AssetTypes.All ) Calls.AssetSystem.RegisterAssetType( type.Index, type );
		Calls.AssetSystem.PreInitialize();
	}

	public static void Shutdown()
	{
		foreach ( var root in roots ) DisposeWatcher( root );
		Started = false;
	}

	static List<(string Name, string Path)> MountOrder()
	{
		var mounts = AssetRoots.EngineMountOrder( GameFolder ).Select( x => (Name: x.Name, Path: x.FullPath) ).ToList();
		foreach ( var path in FullFileSystem.SearchPaths ) mounts.Add( (path.Ident, path.FullPath) );

		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		return [.. mounts.Where( x => Directory.Exists( x.Path ) && seen.Add( Path.TrimEndingDirectorySeparator( Path.GetFullPath( x.Path ) ) ) )];
	}

	public static void UpdateMods()
	{
		var wanted = MountOrder();
		var added = new List<Root>();

		foreach ( var root in roots.Where( r => r.Mounted && !wanted.Any( w => SamePath( w.Path, r.FullPath ) ) ).ToList() )
		{
			root.Mounted = false;
			DisposeWatcher( root );
			foreach ( var asset in assets.Where( a => a.Root == root && !a.Deleted ) )
			{
				asset.Deleted = true;
				Calls.AssetSystem.AssetChanged( asset.Index );
			}
		}

		foreach ( var (name, path) in wanted )
		{
			var root = roots.FirstOrDefault( r => SamePath( r.FullPath, path ) );
			if ( root is { Mounted: true } ) continue;

			if ( root is null )
			{
				root = new Root { Name = name, FullPath = Path.GetFullPath( path ) };
				roots.Add( root );
			}

			root.Mounted = true;
			added.Add( root );
		}

		// Order the roots as mounted, so resolution and lookups by relative path prefer the later ones
		roots.Sort( ( a, b ) => wanted.FindIndex( w => SamePath( w.Path, a.FullPath ) ).CompareTo( wanted.FindIndex( w => SamePath( w.Path, b.FullPath ) ) ) );
		resolver = AssetRoots.FromMountOrder( roots.Where( r => r.Mounted ).Select( r => new AssetRoot( r.Name, r.FullPath ) ) );
		referencing = null;

		listing = ++listings;
		try
		{
			foreach ( var root in added )
			{
				Scan( root, describe: false );
				Watch( root );
			}

			ReadReferences( assets.Where( a => added.Contains( a.Root ) ) );
			Calls.AssetSystem.AssetScanComplete();
		}
		finally
		{
			listing = 0;
		}
	}

	// On workers: managed code asks for each asset's references one at a time on the main thread when the scan completes, and a project's thousands of files mostly wait on the disk.
	static void ReadReferences( IEnumerable<AssetFile> list )
	{
		var pending = list.Where( a => a.References is null && !a.Deleted && a.Type.IsResource ).ToList();
		if ( pending.Count == 0 || resolver is not { } roots ) return;

		var read = new AssetReferences[pending.Count];
		var table = redirects;
		System.Threading.Tasks.Parallel.For( 0, pending.Count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Clamp( Environment.ProcessorCount / 2, 1, 8 ) },
			i =>
			{
				// One reader's failure leaves the rest read; an asset asked for again isn't read again
				try { read[i] = AssetReferences.Read( pending[i], roots, table ); }
				catch ( Exception e )
				{
					Runtime.Log( $"asset system: couldn't read {pending[i].RelativePath}'s references: {e.Message}" );
					read[i] = AssetReferences.None;
				}
			} );

		for ( int i = 0; i < pending.Count; i++ ) pending[i].References ??= read[i];
		referencing = null;
	}

	// Without describe, what it adds is described with the rest when the caller completes the scan (AssetSystem.AssetScanComplete)
	static void Scan( Root root, bool describe = true )
	{
		var index = new AssetRoot( root.Name, root.FullPath );
		IEnumerable<string> files;
		try
		{
			files = new AssetRoots( [index] ).Files( index ).ToList();
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			Runtime.Log( $"asset system: couldn't scan {root.FullPath}: {e.Message}" );
			return;
		}

		foreach ( var relative in files.Order( StringComparer.OrdinalIgnoreCase ) )
		{
			Add( root, relative, describe: describe );
		}
	}

	// A resource that appears while the editor runs with no GUID in a .meta is given one, as the native asset system did, so references to it are written with it; files a mount's scan finds are left as they are.
	static AssetFile Add( Root root, string relative, bool appeared = false, bool describe = true )
	{
		// A compiled file (x.scene_c) is never an asset: one taken for an asset was opened in its source's place.
		if ( relative.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) return null;

		var type = AssetTypes.ForPath( relative );
		if ( type is null ) return null;

		var absolute = Path.Combine( root.FullPath, relative.Replace( '/', Path.DirectorySeparatorChar ) );
		if ( byAbsolutePath.TryGetValue( absolute, out var existing ) )
		{
			existing.Listed = listing;
			if ( existing.Deleted )
			{
				existing.Deleted = false;
				existing.References = null;
				referencing = null;
				Calls.AssetSystem.AssetChanged( existing.Index );
			}

			return existing;
		}

		var asset = new AssetFile
		{
			Index = (uint)assets.Count + 1,
			Type = type,
			Root = root,
			RelativePath = relative,
			FallbackGuid = GuidFor( root, relative ),
			Listed = listing,
		};

		if ( appeared && type.IsResource )
		{
			// A .meta that came with the file (copied in beside it) is read first: its GUID is the file's
			if ( File.Exists( absolute + ".meta" ) ) Frtbox.Backend.Resources.ResourceGuids.Changed( relative, true );
			if ( !Frtbox.Backend.Resources.ResourceGuids.TryGetGuid( relative, out _ ) ) Frtbox.Backend.Resources.ResourceGuids.Mint( relative, asset.FallbackGuid );
		}

		assets.Add( asset );
		byAbsolutePath[absolute] = asset;
		referencing = null;

		// Announced, then described: managed code reads its paths and type when it changes, and AssetSystem.RegisterFile loads it straight after.
		Calls.AssetSystem.AssetAdded( asset );
		if ( describe ) Calls.AssetSystem.AssetChanged( asset.Index );
		return asset;
	}

	static Guid GuidFor( Root root, string relative )
	{
		var key = $"{root.Name}|{relative.ToLowerInvariant()}";
		return new Guid( MD5.HashData( Encoding.UTF8.GetBytes( key ) ) );
	}

	// A path to a file of a type a game adds later wasn't a reference when read, so text resources are read again once the game's types are in.
	public static void AddGameResourceType( string title, string extension, bool uncompiled )
	{
		var (type, created) = AssetTypes.AddGameResource( title, extension, uncompiled );
		if ( !created ) return;

		Calls.AssetSystem.RegisterAssetType( type.Index, type );

		// Not a listing (AssetFile.SourceExists): the resolver's index is cached, and may still hold a file deleted since
		foreach ( var root in roots.Where( r => r.Mounted ) )
		{
			foreach ( var relative in resolver.Files( new AssetRoot( root.Name, root.FullPath ) ).Where( x => type.HasExtension( AssetPath.Extension( x ) ) ) )
			{
				Add( root, relative );
			}
		}

		foreach ( var asset in assets.Where( a => a.References is { } read && ScansText( a ) && (read.Extensions.Contains( type.Extension ) || type.AdditionalExtensions.Any( read.Extensions.Contains )) ) ) asset.References = null;
		referencing = null;
		rereadReferences = true;
	}

	static bool ScansText( AssetFile asset ) => AssetPath.Extension( asset.RelativePath ) is not ("vmdl" or "vmat" or "vtex");

	static bool rereadReferences;

	public static AssetFile Register( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;

		// A file just written by its compiled name (a bake's) was written as its source
		var located = Locate( AssetPath.StripCompiledSuffix( path.Replace( '\\', '/' ) ) );
		if ( located is null )
		{
			Runtime.Log( $"asset system: {path} is in no mounted content root" );
			return null;
		}

		resolver?.Invalidate();

		// Its writer may load it at once, before the file watcher tells the resource system's file lists of it; only a file they don't list yet renews them, since a renewal walks every root again and reloads every error resource
		var absolute = Path.GetFullPath( Path.Combine( located.Value.Root.FullPath, located.Value.Relative ) );
		var listed = Frtbox.Backend.Resources.ResourceRoots.Resolve( located.Value.Relative );
		if ( listed is null || !string.Equals( Path.GetFullPath( listed ), absolute, StringComparison.OrdinalIgnoreCase ) ) Frtbox.Backend.Resources.ResourceRoots.FilesChanged();

		return Add( located.Value.Root, located.Value.Relative, appeared: true );
	}

	public static AssetFile Find( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;

		path = AssetPath.StripCompiledSuffix( path.Replace( '\\', '/' ) );
		if ( Path.IsPathRooted( path ) && byAbsolutePath.TryGetValue( Path.GetFullPath( path ), out var asset ) ) return asset;
		return FindRelative( path );
	}

	public static AssetFile FindRelative( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;

		var normalized = AssetPath.Normalize( AssetPath.StripCompiledSuffix( path ) );
		for ( int i = roots.Count - 1; i >= 0; i-- )
		{
			if ( !roots[i].Mounted ) continue;

			var absolute = Path.Combine( roots[i].FullPath, normalized.Replace( '/', Path.DirectorySeparatorChar ) );
			if ( byAbsolutePath.TryGetValue( absolute, out var asset ) ) return asset;
		}

		return null;
	}

	static (Root Root, string Relative)? Locate( string path )
	{
		var full = Path.GetFullPath( path );

		// The deepest root that holds it: a cloud folder can sit inside a project
		foreach ( var root in roots.Where( r => r.Mounted ).OrderByDescending( r => r.FullPath.Length ) )
		{
			var relative = Path.GetRelativePath( root.FullPath, full );
			if ( relative.StartsWith( "..", StringComparison.Ordinal ) || Path.IsPathRooted( relative ) ) continue;
			return (root, relative.Replace( '\\', '/' ));
		}

		return null;
	}

	public static string RelativeToRoot( string path ) => string.IsNullOrEmpty( path ) ? "" : Locate( path )?.Relative ?? "";

	// The first asked is one of many: AssetSystem.Tick asks for each queued asset in turn on the main thread, thousands when a game's types register its scenes and prefabs, so every unread one is read at once, in parallel
	public static void EnsureReferences( AssetFile asset )
	{
		if ( asset.References is not null ) return;
		lock ( reading )
		{
			if ( asset.References is not null ) return;
			if ( !asset.Deleted && asset.Type.IsResource ) ReadReferences( assets );
			asset.References ??= resolver is null ? AssetReferences.None : AssetReferences.Read( asset, resolver, redirects );
			referencing = null;
		}
	}

	static readonly object reading = new();

	public static IEnumerable<AssetFile> References( AssetFile asset, bool deep )
	{
		var found = new List<AssetFile>();
		var seen = new HashSet<AssetFile> { asset };
		var pending = new Queue<AssetFile>( [asset] );

		while ( pending.TryDequeue( out var next ) )
		{
			EnsureReferences( next );
			foreach ( var path in next.References.Assets )
			{
				if ( !byAbsolutePath.TryGetValue( path, out var referenced ) || referenced.Deleted || !seen.Add( referenced ) ) continue;
				found.Add( referenced );
				if ( deep ) pending.Enqueue( referenced );
			}
		}

		return found;
	}

	public static IEnumerable<AssetFile> Referencing( AssetFile asset, bool deep )
	{
		if ( referencing is null )
		{
			var map = new Dictionary<AssetFile, List<AssetFile>>();
			foreach ( var from in assets.Where( a => !a.Deleted && a.Type.IsResource ).ToList() )
			{
				foreach ( var to in References( from, false ) )
				{
					if ( !map.TryGetValue( to, out var list ) ) map[to] = list = [];
					list.Add( from );
				}
			}

			referencing = map;
		}

		var found = new List<AssetFile>();
		var seen = new HashSet<AssetFile> { asset };
		var pending = new Queue<AssetFile>( [asset] );
		while ( pending.TryDequeue( out var next ) )
		{
			if ( !referencing.TryGetValue( next, out var users ) ) continue;
			foreach ( var user in users.Where( seen.Add ) )
			{
				found.Add( user );
				if ( deep ) pending.Enqueue( user );
			}
		}

		return found;
	}

	static void Watch( Root root )
	{
		try
		{
			var watcher = new FileSystemWatcher( root.FullPath )
			{
				IncludeSubdirectories = true,
				NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
				InternalBufferSize = 64 * 1024,
			};

			watcher.Created += ( _, e ) => changes.Enqueue( (WatcherChangeTypes.Created, e.FullPath) );
			watcher.Changed += ( _, e ) => changes.Enqueue( (WatcherChangeTypes.Changed, e.FullPath) );
			watcher.Deleted += ( _, e ) => changes.Enqueue( (WatcherChangeTypes.Deleted, e.FullPath) );
			watcher.Renamed += ( _, e ) =>
			{
				changes.Enqueue( (WatcherChangeTypes.Deleted, e.OldFullPath) );
				changes.Enqueue( (WatcherChangeTypes.Created, e.FullPath) );
			};

			// Too many changes at once: rescan the roots
			watcher.Error += ( _, _ ) => changes.Enqueue( (WatcherChangeTypes.All, root.FullPath) );
			watcher.EnableRaisingEvents = true;
			root.Watcher = watcher;
		}
		catch ( Exception e ) when ( e is IOException or ArgumentException or PlatformNotSupportedException )
		{
			Runtime.Log( $"asset system: can't watch {root.FullPath}: {e.Message}" );
		}
	}

	static void DisposeWatcher( Root root )
	{
		root.Watcher?.Dispose();
		root.Watcher = null;
	}

	public static void RunFrame()
	{
		if ( rereadReferences )
		{
			rereadReferences = false;
			ReadReferences( assets );
		}

		if ( changes.IsEmpty ) return;

		// A file written in steps raises several events: each path once, with whether its content changed
		var batch = new List<string>();
		var rescans = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var touched = new Dictionary<string, bool>( StringComparer.OrdinalIgnoreCase );
		while ( changes.TryDequeue( out var change ) )
		{
			if ( change.Change == WatcherChangeTypes.All )
			{
				rescans.Add( change.Path );
				continue;
			}

			if ( AssetTypes.ForPath( change.Path ) is null ) continue;

			var full = Path.GetFullPath( change.Path );
			if ( !touched.TryGetValue( full, out var changed ) ) batch.Add( full );
			touched[full] = changed || change.Change == WatcherChangeTypes.Changed;
		}

		resolver?.Invalidate();

		foreach ( var path in rescans )
		{
			if ( roots.FirstOrDefault( r => SamePath( r.FullPath, path ) ) is { Mounted: true } root ) Scan( root );
			epoch++;
		}

		foreach ( var path in batch )
		{
			var exists = File.Exists( path );
			byAbsolutePath.TryGetValue( path, out var asset );

			if ( exists && (asset is null || asset.Deleted) )
			{
				if ( Locate( path ) is not { } located || Add( located.Root, located.Relative, appeared: true ) is null ) continue;
			}
			else if ( !exists && asset is { Deleted: false } )
			{
				asset.Deleted = true;
				referencing = null;
				Calls.AssetSystem.AssetChanged( asset.Index );
			}
			else if ( exists && asset is not null && touched[path] )
			{
				asset.References = null;
				referencing = null;
				Calls.AssetSystem.AssetChanged( asset.Index );
			}
			else
			{
				continue;
			}

			epoch++;
		}
	}

	static bool SamePath( string a, string b ) =>
		string.Equals( Path.TrimEndingDirectorySeparator( Path.GetFullPath( a ) ), Path.TrimEndingDirectorySeparator( Path.GetFullPath( b ) ), StringComparison.OrdinalIgnoreCase );
}

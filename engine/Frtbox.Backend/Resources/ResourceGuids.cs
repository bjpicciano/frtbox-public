using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Frtbox.Assets.Paths;
using Frtbox.Backend.FileSystem;

namespace Frtbox.Backend.Resources;

// GUIDs come from .meta sidecars; nothing is written here. The engine scans before any project is mounted, so a search path change makes the database stale: else the editor saved resources by path alone where s&box writes { Id, Path }
internal static class ResourceGuids
{
	static readonly object sync = new();
	static Dictionary<string, Guid> byPath = new( StringComparer.Ordinal );
	static Dictionary<Guid, string> byGuid = [];

	static int generation;
	static int builtFor = -1;

	static ResourceGuids()
	{
		FullFileSystem.Changed += () => Interlocked.Increment( ref generation );
	}

	// Only .meta files changed since the last scan are opened: reading a project's thousands of them was most of the engine's start
	public static void Rebuild() => Rebuild( rescan: true );

	// A game's mount change (its menu's, then its own) rescans only the roots it added: nothing writes .meta files under a game, and Changed drops the scans.
	// The editor and tests write them, and a rebuild for a mount change is what picks those up
	static readonly Dictionary<string, List<(string Path, Guid Guid)>> scans = new( StringComparer.OrdinalIgnoreCase );
	static int scansDropped;
	static bool ReuseScans => (Runtime.Mode & (HostMode.Editor | HostMode.Tool | HostMode.Test)) == 0;

	static void Rebuild( bool rescan )
	{
		var scanning = Volatile.Read( ref generation );
		var dropped = Volatile.Read( ref scansDropped );
		var roots = ResourceRoots.MountOrder();
		var paths = new Dictionary<string, Guid>( StringComparer.Ordinal );
		var names = new Dictionary<Guid, string>();

		// Mount order: a later root's .meta replaces an earlier one's for the same path, as its file shadows the other's
		foreach ( var root in roots )
		{
			List<(string Path, Guid Guid)> scanned;
			lock ( scans )
				if ( rescan || !ReuseScans || !scans.TryGetValue( root.FullPath, out scanned ) ) scanned = null;
			if ( scanned is null )
			{
				scanned = Scan( root.FullPath );
				if ( scanned is null ) continue;
				lock ( scans )
					if ( ReuseScans && scansDropped == dropped ) scans[root.FullPath] = scanned;
			}

			foreach ( var (path, g) in scanned )
			{
				var key = AssetPath.Key( path );
				if ( paths.TryGetValue( key, out var old ) ) names.Remove( old );
				paths[key] = g;
				names[g] = path;
			}
		}

		lock ( sync )
		{
			// A scan of older roots that finishes after one of newer roots doesn't replace it
			if ( scanning < builtFor ) return;
			foreach ( var key in unwritten )
			{
				if ( paths.ContainsKey( key ) || !byPath.TryGetValue( key, out var minted ) || names.ContainsKey( minted ) ) continue;
				paths[key] = minted;
				names[minted] = byGuid[minted];
			}
			byPath = paths;
			byGuid = names;
			builtFor = scanning;
		}
	}

	static List<(string Path, Guid Guid)> Scan( string root )
	{
		List<(string File, long Length, long Ticks)> metas;
		try
		{
			var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
			metas = new System.IO.Enumeration.FileSystemEnumerable<(string, long, long)>( root, ( ref System.IO.Enumeration.FileSystemEntry e ) => (e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcTicks), options )
			{
				ShouldIncludePredicate = ( ref System.IO.Enumeration.FileSystemEntry e ) => !e.IsDirectory && e.FileName.EndsWith( ".meta", StringComparison.OrdinalIgnoreCase ),
			}.ToList();
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { return null; }

		var index = IndexFile( root );
		var known = ResourceGuidIndex.Read( index );
		var baked = Baked();
		var found = new ConcurrentBag<(string File, long Length, long Ticks, Guid? Guid)>();
		int parsed = 0;
		Parallel.ForEach( metas, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp( Environment.ProcessorCount / 2, 1, 8 ) }, meta =>
		{
			Guid? guid;
			if ( known.TryGetValue( meta.File, out var k ) && k.Length == meta.Length && k.Ticks == meta.Ticks ) guid = k.Guid;
			else if ( baked.Entries.Count > 0 && baked.Entries.TryGetValue( Path.GetRelativePath( baked.Folder, meta.File ).Replace( '\\', '/' ), out var b ) && b.Length == meta.Length ) guid = b.Guid;
			else
			{
				guid = ResourceGuidIndex.MetaGuid( meta.File );
				Interlocked.Increment( ref parsed );
			}
			found.Add( (meta.File, meta.Length, meta.Ticks, guid) );
		} );

		// What an export's bake answers needs no index of its own
		if ( parsed > 0 && (found.Count != known.Count || found.Any( x => !known.TryGetValue( x.File, out var k ) || k.Length != x.Length || k.Ticks != x.Ticks )) )
			WriteIndex( index, found );

		return [.. found.Where( x => x.Guid is not null ).Select( x => (AssetPath.Normalize( Path.GetRelativePath( root, x.File[..^".meta".Length] ) ), x.Guid.Value) )];
	}

	// An export's baked index: a file the length it was is taken as unchanged
	sealed record BakedGuids( string Folder, Dictionary<string, (long Length, long Ticks, Guid? Guid)> Entries );
	static BakedGuids baked;

	static BakedGuids Baked()
	{
		var folder = Core.Platform.GameFolder;
		var current = Volatile.Read( ref baked );
		if ( current is not null && current.Folder == folder ) return current;
		var entries = string.IsNullOrEmpty( folder ) ? new Dictionary<string, (long Length, long Ticks, Guid? Guid)>() : ResourceGuidIndex.Read( ResourceGuidIndex.BakedPath( folder ) );
		current = new BakedGuids( folder, entries );
		Volatile.Write( ref baked, current );
		return current;
	}

	static string IndexFile( string root ) => Path.Combine( Core.Platform.GameFolder, ".source2", "resourceguids",
		Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( System.Text.Encoding.UTF8.GetBytes( Path.GetFullPath( root ).ToLowerInvariant() ) ) )[..16] + ".bin" );

	static void WriteIndex( string file, IReadOnlyCollection<(string File, long Length, long Ticks, Guid? Guid)> entries )
	{
		try { ResourceGuidIndex.Write( file, entries ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
	}

	static void EnsureBuilt()
	{
		if ( Volatile.Read( ref builtFor ) == Volatile.Read( ref generation ) ) return;
		Rebuild( rescan: false );
	}

	public static void Changed( string resourcePath, bool exists )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) ) return;
		EnsureBuilt();
		lock ( scans )
		{
			scans.Clear();
			scansDropped++;
		}

		var path = AssetPath.Normalize( resourcePath );
		var key = AssetPath.Key( path );
		Guid? guid = null;

		if ( exists )
		{
			// The .meta beside the file that wins resolution; a new file may not be in the roots' file lists yet
			ResourceRoots.FilesChanged();
			foreach ( var root in ResourceRoots.Current.SearchOrder )
			{
				var meta = Path.Combine( root.FullPath, path + ".meta" );
				if ( File.Exists( meta ) || File.Exists( Path.Combine( root.FullPath, path ) ) )
				{
					guid = File.Exists( meta ) ? ResourceGuidIndex.MetaGuid( meta ) : null;
					break;
				}
			}
		}

		lock ( sync )
		{
			if ( byPath.Remove( key, out var old ) && byGuid.TryGetValue( old, out var oldPath ) && AssetPath.Key( oldPath ) == key ) byGuid.Remove( old );
			if ( guid is { } g )
			{
				// A GUID now at a new path (a rename) leaves its old one
				if ( byGuid.TryGetValue( g, out var previous ) ) byPath.Remove( AssetPath.Key( previous ) );
				byPath[key] = g;
				byGuid[g] = path;
			}
		}
	}

	static readonly HashSet<string> unwritten = new( StringComparer.Ordinal );

	// As the native database minted one for a new asset in the editor
	public static void Mint( string resourcePath, Guid guid )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) || guid == Guid.Empty ) return;
		EnsureBuilt();
		var path = AssetPath.Normalize( resourcePath );
		var key = AssetPath.Key( path );
		lock ( sync )
		{
			if ( byPath.ContainsKey( key ) || byGuid.ContainsKey( guid ) ) return;
			byPath[key] = guid;
			byGuid[guid] = path;
			unwritten.Add( key );
		}
	}

	public static bool TakeUnwritten( string resourcePath )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) ) return false;
		lock ( sync ) return unwritten.Remove( AssetPath.Key( resourcePath ) );
	}

	public static bool TryGetGuid( string resourcePath, out Guid guid )
	{
		guid = default;
		if ( string.IsNullOrWhiteSpace( resourcePath ) ) return false;
		EnsureBuilt();
		lock ( sync ) return byPath.TryGetValue( AssetPath.Key( resourcePath ), out guid );
	}

	public static string PathOf( Guid guid )
	{
		if ( guid == Guid.Empty ) return null;
		EnsureBuilt();
		lock ( sync ) return byGuid.TryGetValue( guid, out var path ) ? path : null;
	}
}

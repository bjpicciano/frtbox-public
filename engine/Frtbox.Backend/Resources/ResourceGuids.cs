using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
	public static void Rebuild()
	{
		var scanning = Volatile.Read( ref generation );
		var roots = ResourceRoots.MountOrder();
		var paths = new Dictionary<string, Guid>( StringComparer.Ordinal );
		var names = new Dictionary<Guid, string>();

		// Mount order: a later root's .meta replaces an earlier one's for the same path, as its file shadows the other's
		foreach ( var root in roots )
		{
			List<(string File, long Length, long Ticks)> metas;
			try
			{
				var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
				metas = new System.IO.Enumeration.FileSystemEnumerable<(string, long, long)>( root.FullPath, ( ref System.IO.Enumeration.FileSystemEntry e ) => (e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcTicks), options )
				{
					ShouldIncludePredicate = ( ref System.IO.Enumeration.FileSystemEntry e ) => !e.IsDirectory && e.FileName.EndsWith( ".meta", StringComparison.OrdinalIgnoreCase ),
				}.ToList();
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { continue; }

			var index = IndexFile( root.FullPath );
			var known = ReadIndex( index );
			var found = new ConcurrentBag<(string File, long Length, long Ticks, Guid? Guid)>();
			Parallel.ForEach( metas, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp( Environment.ProcessorCount / 2, 1, 8 ) }, meta =>
			{
				var guid = known.TryGetValue( meta.File, out var k ) && k.Length == meta.Length && k.Ticks == meta.Ticks ? k.Guid : Read( meta.File );
				found.Add( (meta.File, meta.Length, meta.Ticks, guid) );
			} );

			foreach ( var (file, _, _, guid) in found )
			{
				if ( guid is not { } g ) continue;
				var path = AssetPath.Normalize( Path.GetRelativePath( root.FullPath, file[..^".meta".Length] ) );
				var key = AssetPath.Key( path );
				if ( paths.TryGetValue( key, out var old ) ) names.Remove( old );
				paths[key] = g;
				names[g] = path;
			}

			if ( found.Count != known.Count || found.Any( x => !known.TryGetValue( x.File, out var k ) || k.Length != x.Length || k.Ticks != x.Ticks ) )
				WriteIndex( index, found );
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

	static string IndexFile( string root ) => Path.Combine( Core.Platform.GameFolder, ".source2", "resourceguids",
		Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( System.Text.Encoding.UTF8.GetBytes( Path.GetFullPath( root ).ToLowerInvariant() ) ) )[..16] + ".bin" );

	const int IndexFormat = 1;

	static Dictionary<string, (long Length, long Ticks, Guid? Guid)> ReadIndex( string file )
	{
		var known = new Dictionary<string, (long, long, Guid?)>( StringComparer.OrdinalIgnoreCase );
		try
		{
			using var reader = new BinaryReader( File.OpenRead( file ) );
			if ( reader.ReadInt32() != IndexFormat ) return known;
			for ( int n = reader.ReadInt32(), i = 0; i < n; i++ )
			{
				var path = reader.ReadString();
				var length = reader.ReadInt64();
				var ticks = reader.ReadInt64();
				Guid? guid = reader.ReadBoolean() ? new Guid( reader.ReadBytes( 16 ) ) : null;
				known[path] = (length, ticks, guid);
			}
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or EndOfStreamException or ArgumentException )
		{
			known.Clear();
		}

		return known;
	}

	static void WriteIndex( string file, IReadOnlyCollection<(string File, long Length, long Ticks, Guid? Guid)> entries )
	{
		try
		{
			Directory.CreateDirectory( Path.GetDirectoryName( file ) );
			var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
			using ( var writer = new BinaryWriter( File.Create( temporary ) ) )
			{
				writer.Write( IndexFormat );
				writer.Write( entries.Count );
				foreach ( var (path, length, ticks, guid) in entries )
				{
					writer.Write( path );
					writer.Write( length );
					writer.Write( ticks );
					writer.Write( guid.HasValue );
					if ( guid is { } g ) writer.Write( g.ToByteArray() );
				}
			}

			File.Move( temporary, file, overwrite: true );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
	}

	static void EnsureBuilt()
	{
		if ( Volatile.Read( ref builtFor ) == Volatile.Read( ref generation ) ) return;
		Rebuild();
	}

	static Guid? Read( string metaFile )
	{
		try
		{
			using var stream = new FileStream( metaFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete );
			using var doc = JsonDocument.Parse( stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } );
			if ( doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty( "guid", out var value ) && value.ValueKind == JsonValueKind.String && Guid.TryParse( value.GetString(), out var guid ) && guid != Guid.Empty )
				return guid;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or JsonException ) { }

		return null;
	}

	public static void Changed( string resourcePath, bool exists )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) ) return;
		EnsureBuilt();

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
					guid = File.Exists( meta ) ? Read( meta ) : null;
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

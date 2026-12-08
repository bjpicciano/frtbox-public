using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Frtbox.Import.Native;

namespace Frtbox.Import.Cache;

// A key hashes everything that decides an entry, so invalidation needs no bookkeeping; stale entries age out under the size cap.
// An optimisation, never a requirement: any I/O failure is a miss or a skipped write, and the import goes on cold.
// Shared by an editor, game instances and a dedicated server: entries are renamed into place and checksummed, so a reader sees a whole entry or a miss.
public sealed class ImportCache
{
	// Bump when the entry format changes; a change to importer code is already in every key (ManagedBuild).
	public const int ImporterVersion = 7;

	// Holds several projects' imports while bounding a machine short on disk.
	public const long DefaultMaxBytes = 2L << 30;

	const uint Magic = 0x504D4946; // "FIMP"
	const int FormatVersion = 1;
	const int HeaderSize = 4 + 4 + 1 + 8 + 32;
	const int WritesBetweenSizeChecks = 256;

	public string Directory { get; }
	public long MaxBytes { get; }

	public const string BakedFile = "baked";

	// A bake's entries are the only copy of the mesh files the export replaced with stand-ins, so it is never trimmed.
	public bool Baked { get; private set; }

	public bool Writable { get; private set; } = true;

	public Action<string>? Log { get; init; }

	public int Hits => hits;
	public int Misses => misses;
	public int Writes => writes;
	public int Rejected => rejected;
	public int SkippedWrites => skipped;
	public int Pruned => pruned;
	int hits, misses, writes, rejected, skipped, pruned, writesSinceCheck;
	readonly HashSet<string> reported = [];

	public ImportCache( string directory, long maxBytes = DefaultMaxBytes, Action<string>? log = null )
	{
		Directory = Path.GetFullPath( directory );
		MaxBytes = maxBytes;
		Log = log;
		Baked = File.Exists( Path.Combine( Directory, BakedFile ) );
		try
		{
			System.IO.Directory.CreateDirectory( Directory );
		}
		catch ( Exception e ) when ( IsIo( e ) )
		{
			Writable = false;
			Report( "open", $"the import cache {Directory} cannot be created ({e.Message}); importing without it" );
			return;
		}
		if ( !Baked ) Trim();
	}

	public static string ForProject( string projectDirectory ) => Path.Combine( projectDirectory, ".sbox", "frtbox", "import" );

	public void MarkBaked()
	{
		File.WriteAllText( Path.Combine( Directory, BakedFile ), "Filled by an export: never trimmed.\n" );
		Baked = true;
		recording = true;
	}

	public const string BakedSourcesFile = "baked-sources.bin";
	static readonly byte[] SourcesMagic = "FRTBOX-BAKED-SOURCES 1\n"u8.ToArray();

	// A bake records the content hash of each source its keys were made from, so the game keys an entry without reading and hashing the source again.
	// Paths are relative to the export, which may be moved; a source the length it was baked at is taken as unchanged, as an export's files are its own
	Dictionary<string, (long Length, string Hash)>? bakedSources;
	readonly ConcurrentDictionary<string, (long Length, string Hash)> hashed = new( StringComparer.OrdinalIgnoreCase );
	bool recording;

	Dictionary<string, (long Length, string Hash)> BakedSources => Volatile.Read( ref bakedSources ) ?? Interlocked.CompareExchange( ref bakedSources, ReadBakedSources(), null ) ?? bakedSources!;

	string? InExport( string fullPath )
	{
		try
		{
			if ( Path.GetDirectoryName( Directory ) is not { } export ) return null;
			var relative = Path.GetRelativePath( export, Path.GetFullPath( fullPath ) );
			if ( relative == "." || relative.StartsWith( "..", StringComparison.Ordinal ) || Path.IsPathRooted( relative ) ) return null;
			return relative.Replace( '\\', '/' );
		}
		catch ( Exception e ) when ( IsIo( e ) ) { return null; }
	}

	public bool TryBakedHash( string fullPath, out string hash )
	{
		hash = "";
		if ( !Baked || recording || BakedSources.Count == 0 || InExport( fullPath ) is not { } relative || !BakedSources.TryGetValue( relative, out var known ) ) return false;
		try
		{
			if ( new FileInfo( fullPath ) is not { Exists: true } info || info.Length != known.Length ) return false;
		}
		catch ( Exception e ) when ( IsIo( e ) ) { return false; }
		hash = known.Hash;
		return true;
	}

	public void Hashed( string fullPath, long length, string hash )
	{
		if ( recording && InExport( fullPath ) is { } relative ) hashed[relative] = (length, hash);
	}

	public static string HashFile( ImportCache? cache, string fullPath )
	{
		if ( cache is not null && cache.TryBakedHash( fullPath, out var known ) ) return known;
		var bytes = File.ReadAllBytes( fullPath );
		var hash = HashContent( bytes );
		cache?.Hashed( fullPath, bytes.Length, hash );
		return hash;
	}

	public void WriteBakedSources()
	{
		var file = Path.Combine( Directory, BakedSourcesFile );
		var temp = $"{file}.{System.Environment.ProcessId}.tmp";
		using ( var writer = new BinaryWriter( File.Create( temp ), Encoding.UTF8 ) )
		{
			writer.Write( SourcesMagic );
			var entries = hashed.ToArray();
			writer.Write( entries.Length );
			foreach ( var (path, (length, hash)) in entries.OrderBy( e => e.Key, StringComparer.Ordinal ) )
			{
				writer.Write( path );
				writer.Write( length );
				writer.Write( hash );
			}
		}
		File.Move( temp, file, overwrite: true );
	}

	Dictionary<string, (long Length, string Hash)> ReadBakedSources()
	{
		var sources = new Dictionary<string, (long, string)>( StringComparer.OrdinalIgnoreCase );
		if ( !Baked ) return sources;
		try
		{
			using var reader = new BinaryReader( File.OpenRead( Path.Combine( Directory, BakedSourcesFile ) ), Encoding.UTF8 );
			if ( !reader.ReadBytes( SourcesMagic.Length ).AsSpan().SequenceEqual( SourcesMagic ) ) return sources;
			for ( int n = reader.ReadInt32(), i = 0; i < n; i++ )
			{
				var path = reader.ReadString();
				var length = reader.ReadInt64();
				var hash = reader.ReadString();
				sources[path] = (length, hash);
			}
		}
		catch ( Exception e ) when ( IsIo( e ) || e is EndOfStreamException or FormatException )
		{
			sources.Clear();
		}
		return sources;
	}

	public static string ForExport( string gameDirectory ) => Path.Combine( gameDirectory, "imported" );

	// So data made by another build of the library, or without it (no tangents), never stands in.
	public static string NativeBuild => nativeBuild.Value;

	static readonly Lazy<string> nativeBuild = new( () =>
	{
		try
		{
			return AssetLib.TryLocate() is { } path ? Convert.ToHexStringLower( SHA256.HashData( File.ReadAllBytes( path ) ) )[..16] : "no-assetlib";
		}
		catch ( IOException )
		{
			return "no-assetlib";
		}
	} );

	// So a fix to an importer reaches every warm cache.
	public static string ManagedBuild => managedBuild.Value;

	static readonly Lazy<string> managedBuild = new( () => $"{CodeOf( typeof( ImportCache ).Assembly )},{CodeOf( typeof( Frtbox.Assets.Paths.AssetPath ).Assembly )}" );

	// A deterministic build gives unchanged code the same module id and ReadyToRun keeps it, so an export's baked entries match the game's keys.
	public static string CodeOf( System.Reflection.Assembly assembly ) => assembly.ManifestModule.ModuleVersionId.ToString( "N" )[..16];

	public static string HashContent( ReadOnlySpan<byte> content ) => Convert.ToHexStringLower( SHA256.HashData( content ) );

	public static string Key( string kind, params string[] parts )
	{
		var sb = new StringBuilder().Append( kind ).Append( '|' ).Append( ImporterVersion ).Append( '|' ).Append( NativeBuild ).Append( '|' ).Append( ManagedBuild );
		foreach ( var p in parts ) sb.Append( '|' ).Append( p );
		return $"{kind}-{Convert.ToHexStringLower( SHA256.HashData( Encoding.UTF8.GetBytes( sb.ToString() ) ) )[..40]}";
	}

	static bool IsIo( Exception e ) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException;

	void Report( string kind, string message )
	{
		lock ( reported )
			if ( !reported.Add( kind ) ) return;
		Log?.Invoke( message );
	}

	string PathOf( string key ) => Path.Combine( Directory, key[..Math.Min( key.Length, key.IndexOf( '-' ) + 3 )], key + ".bin" );

	internal static readonly TimeSpan TouchInterval = TimeSpan.FromDays( 1 );

	public bool TryRead<T>( string key, Func<BinaryReader, T> read, out T value )
	{
		value = default!;
		var path = PathOf( key );
		byte[] bytes;
		try
		{
			using var stream = new FileStream( path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete );
			bytes = new byte[stream.Length];
			stream.ReadExactly( bytes );
		}
		catch ( Exception e ) when ( IsIo( e ) || e is OutOfMemoryException )
		{
			// Missing, being replaced or pruned by another process, unreadable: all just misses.
			Interlocked.Increment( ref misses );
			return false;
		}

		// A bake's entries are written once, by the export, and a write after it is flushed (Write): hashing each again on every launch would be most of reading them
		if ( !Unwrap( bytes, verify: !Baked, out var payload ) )
		{
			Reject( path );
			return false;
		}
		try
		{
			using var reader = new BinaryReader( payload, Encoding.UTF8 );
			value = read( reader );
		}
		catch ( Exception e ) when ( e is EndOfStreamException or InvalidDataException or ArgumentException or OverflowException or OutOfMemoryException or IndexOutOfRangeException or FormatException )
		{
			Reject( path );
			return false;
		}
		Interlocked.Increment( ref hits );
		// A bake is never trimmed, so its entries need no touch
		if ( Baked ) return true;
		// Touch, so the size cap keeps what is in use: at most once a day an entry. Setting a file's time opens it for
		// writing, which costs far more than the read (a file-system filter scans a file closed after a write), so an
		// entry touched today is left alone; the cap only needs to tell entries in use from ones long unused.
		try
		{
			if ( DateTime.UtcNow - File.GetLastWriteTimeUtc( path ) > TouchInterval ) File.SetLastWriteTimeUtc( path, DateTime.UtcNow );
		}
		catch ( Exception e ) when ( IsIo( e ) ) { }
		return true;
	}

	void Reject( string path )
	{
		Interlocked.Increment( ref rejected );
		Interlocked.Increment( ref misses );
		// A bake isn't written again: a rejected entry of it stays, as it may hold the only copy of what it made (a source an export replaced with a stand-in)
		if ( !Baked ) TryDelete( path );
	}

	public void Write( string key, Action<BinaryWriter> write, bool compress = false )
	{
		if ( !Writable )
		{
			Interlocked.Increment( ref skipped );
			return;
		}
		byte[] bytes;
		try
		{
			bytes = Wrap( write, compress );
		}
		catch ( OutOfMemoryException )
		{
			Interlocked.Increment( ref skipped );
			Report( "memory", "an import cache entry was too large to write; skipped" );
			return;
		}

		var path = PathOf( key );
		var temp = $"{path}.{System.Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
		try
		{
			System.IO.Directory.CreateDirectory( Path.GetDirectoryName( path )! );
			// Not forced to disk: an entry carries its length and hash, so one a crash or power loss leaves torn is a miss
			// (Reject) and imported again, and a flush for each of a cold load's hundreds of entries is a disk sync apiece.
			// A baked cache's entries aren't verified when read (TryRead), so one written after its bake is forced to disk.
			using ( var stream = new FileStream( temp, FileMode.CreateNew, FileAccess.Write, FileShare.None ) )
			{
				stream.Write( bytes );
				if ( Baked && !recording ) stream.Flush( flushToDisk: true );
			}
			File.Move( temp, path, overwrite: true );
			Interlocked.Increment( ref writes );
		}
		catch ( Exception e ) when ( IsIo( e ) )
		{
			// Read-only folder, full disk, or another process holding or replacing the entry (whose bytes are the same).
			Interlocked.Increment( ref skipped );
			if ( !File.Exists( path ) ) Report( "write", $"the import cache {Directory} cannot be written ({e.Message}); imports go on without storing results" );
		}
		finally
		{
			TryDelete( temp );
		}

		if ( !Baked && Interlocked.Increment( ref writesSinceCheck ) >= WritesBetweenSizeChecks )
		{
			Interlocked.Exchange( ref writesSinceCheck, 0 );
			Trim();
		}
	}

	static byte[] Wrap( Action<BinaryWriter> write, bool compress )
	{
		var payload = new MemoryStream();
		using ( var writer = new BinaryWriter( payload, Encoding.UTF8, leaveOpen: true ) ) write( writer );
		var raw = payload.ToArray();
		byte[] body = raw;
		if ( compress )
		{
			var packed = new MemoryStream();
			using ( var z = new ZLibStream( packed, CompressionLevel.Fastest, leaveOpen: true ) ) z.Write( raw );
			body = packed.ToArray();
		}
		var bytes = new byte[HeaderSize + body.Length];
		BinaryPrimitives.WriteUInt32LittleEndian( bytes, Magic );
		BinaryPrimitives.WriteInt32LittleEndian( bytes.AsSpan( 4 ), FormatVersion );
		bytes[8] = compress ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteInt64LittleEndian( bytes.AsSpan( 9 ), body.Length );
		SHA256.HashData( body, bytes.AsSpan( 17, 32 ) );
		body.CopyTo( bytes, HeaderSize );
		return bytes;
	}

	static bool Unwrap( byte[] bytes, bool verify, out MemoryStream payload )
	{
		payload = new MemoryStream( Array.Empty<byte>(), writable: false );
		if ( bytes.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian( bytes ) != Magic || BinaryPrimitives.ReadInt32LittleEndian( bytes.AsSpan( 4 ) ) != FormatVersion ) return false;
		long length = BinaryPrimitives.ReadInt64LittleEndian( bytes.AsSpan( 9 ) );
		if ( length != bytes.Length - HeaderSize ) return false;
		if ( verify )
		{
			Span<byte> hash = stackalloc byte[32];
			SHA256.HashData( bytes.AsSpan( HeaderSize ), hash );
			if ( !hash.SequenceEqual( bytes.AsSpan( 17, 32 ) ) ) return false;
		}
		if ( bytes[8] == 0 )
		{
			payload = new MemoryStream( bytes, HeaderSize, bytes.Length - HeaderSize, writable: false );
			return true;
		}
		try
		{
			using var z = new ZLibStream( new MemoryStream( bytes, HeaderSize, bytes.Length - HeaderSize ), CompressionMode.Decompress );
			var output = new MemoryStream();
			z.CopyTo( output );
			output.Position = 0;
			payload = output;
			return true;
		}
		catch ( InvalidDataException )
		{
			return false;
		}
	}

	public int Trim()
	{
		int removed = 0;
		try
		{
			var now = DateTime.UtcNow;
			var entries = new List<FileInfo>();
			long total = 0;
			foreach ( var file in new DirectoryInfo( Directory ).EnumerateFiles( "*", SearchOption.AllDirectories ) )
			{
				if ( file.Name.EndsWith( ".tmp", StringComparison.Ordinal ) )
				{
					if ( now - file.LastWriteTimeUtc > TimeSpan.FromHours( 1 ) && TryDelete( file.FullName ) ) removed++;
					continue;
				}
				entries.Add( file );
				total += file.Length;
			}
			if ( total > MaxBytes && !Baked )
			{
				foreach ( var file in entries.OrderBy( f => f.LastWriteTimeUtc ) )
				{
					if ( total <= MaxBytes * 3 / 4 ) break;
					if ( TryDelete( file.FullName ) )
					{
						total -= file.Length;
						removed++;
					}
				}
			}
		}
		catch ( Exception e ) when ( IsIo( e ) )
		{
		}
		Interlocked.Add( ref pruned, removed );
		return removed;
	}

	static bool TryDelete( string path )
	{
		try
		{
			File.Delete( path );
			return true;
		}
		catch ( Exception e ) when ( IsIo( e ) ) { return false; }
	}
}

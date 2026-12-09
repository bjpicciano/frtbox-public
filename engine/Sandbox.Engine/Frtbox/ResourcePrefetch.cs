using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace Sandbox;

// A game's resources load in order on the main thread, and each read there waits on the disk: they're read and parsed a batch ahead on other threads instead.
// The loader starts one per mount it walks and serves each of its own loads from it (Serve): only that load's read takes what was read of its file (ResourceSystem.LoadGameResource). Any other load reads the file itself and waits on nothing here, as without it.
internal sealed class ResourcePrefetch : IDisposable
{
	// Small, and a few ahead: the main thread waits for a whole batch when it catches up. Less ahead once what's read and not taken is large, as a few big scenes would be
	const int Batch = 16;
	const int Ahead = 8;
	const long Budget = 64 << 20;

	// The engine's scene and prefab upgraders only rewrite JSON, so they run here: what one changed is written and parsed again, as deserializing it would have done, and the load takes it as just parsed
	static readonly Dictionary<string, Type> upgradedAhead = new( StringComparer.OrdinalIgnoreCase ) { [".scene"] = typeof( SceneFile ), [".prefab"] = typeof( PrefabFile ) };

	// A scene is large and slow to upgrade, where what's around it loads fast: each starts at once, a few at a time, rather than when the load nears it
	const string Early = ".scene";
	const int EarlyAtOnce = 3;

	// As GameResource.LoadFromJson parses; what it's given is parsed there again where its options differ (ParsesAs)
	static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 512 };
	static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

	// Only the loop's thread, and only while it loads that file: the loop yields between its loads, and what runs then isn't served
	[ThreadStatic] static (ResourcePrefetch Prefetch, string File) serving;
	[ThreadStatic] static JsonObject handedOver;

	long pending;

	readonly JsonSerializerOptions options = Json.options;
	readonly BaseFileSystem fileSystem;
	readonly string[] files;
	readonly Dictionary<string, int> index;
	readonly Task<(byte[] Data, JsonObject Parsed)[]>[] batches;
	readonly HashSet<string> early = new( StringComparer.Ordinal );
	readonly Dictionary<string, Task<(byte[] Data, JsonObject Parsed)>> started = new( StringComparer.Ordinal );

	// The last one taken, until its bytes are loaded (HandOver)
	(byte[] Data, JsonObject Parsed) taken;

	ResourcePrefetch( BaseFileSystem fileSystem, IEnumerable<string> files )
	{
		this.fileSystem = fileSystem;
		this.files = files.ToArray();
		index = new Dictionary<string, int>( this.files.Length, StringComparer.Ordinal );
		for ( int i = 0; i < this.files.Length; i++ ) index.TryAdd( this.files[i], i );
		batches = new Task<(byte[], JsonObject)[]>[(this.files.Length + Batch - 1) / Batch];

#pragma warning disable CA2000 // The early reads hold it past this load, and waiting asynchronously never makes the wait handle that disposing would free
		var atOnce = new SemaphoreSlim( EarlyAtOnce );
#pragma warning restore CA2000
		foreach ( var file in index.Keys.Where( f => f.EndsWith( Early, StringComparison.OrdinalIgnoreCase ) ) )
		{
			early.Add( file );
			started[file] = Task.Run( async () =>
			{
				await atOnce.WaitAsync();
				try { return Interlocked.Read( ref pending ) < Budget ? Read( file ) : default; }
				finally { atOnce.Release(); }
			} );
		}

		Start( 0 );
	}

	// What the loader's loop loads of a mount's files, as the loop decides it (ResourceLoader.LoadAllGameResourceAsync)
	public static ResourcePrefetch Start( BaseFileSystem fileSystem, IEnumerable<string> files, Dictionary<string, AssetTypeAttribute> types, Dictionary<string, AssetTypeAttribute> sources, ResourceLoader.LoadOptions options )
		=> new( fileSystem, files.Where( f => Loads( f, types, sources, options ) ) );

	static bool Loads( string file, Dictionary<string, AssetTypeAttribute> types, Dictionary<string, AssetTypeAttribute> sources, ResourceLoader.LoadOptions options )
	{
		if ( !types.TryGetValue( System.IO.Path.GetExtension( file ), out var type ) && !sources.TryGetValue( file, out type ) ) return false;
		if ( type.IsUncompiled ) return false;
		if ( options.IncludeExtension is { } include && !include( System.IO.Path.GetExtension( file ) ) ) return false;
		return options.ReloadExisting || !ResourceLibrary.TryGet<GameResource>( file.Trim( '/' ), out var loaded ) || loaded.IsPromise;
	}

	public void Dispose() => taken = default;

	// The loop's own load of this file, until it's done
	public Served Serve( string file )
	{
		serving = (this, file);
		return default;
	}

	public readonly struct Served : IDisposable
	{
		public void Dispose()
		{
			if ( serving.Prefetch is { } prefetch ) prefetch.taken = default;
			serving = default;
			handedOver = null;
		}
	}

	// Null when it isn't the load being served, or the file wasn't read ahead or its read failed: the load reads it itself, as it would have
	public static byte[] Take( BaseFileSystem fileSystem, string file )
	{
		var (prefetch, served) = serving;
		if ( prefetch is null || prefetch.fileSystem != fileSystem || !string.Equals( served, file, StringComparison.Ordinal ) || !prefetch.index.Remove( file, out var i ) ) return null;

		var batch = i / Batch;
		prefetch.Start( batch );
		for ( int b = batch + 1; b <= batch + Ahead && Interlocked.Read( ref prefetch.pending ) < Budget; b++ ) prefetch.Start( b );

		if ( prefetch.started.Remove( file, out var own ) )
		{
			prefetch.taken = own.GetAwaiter().GetResult();
		}
		else
		{
			var data = prefetch.batches[batch].GetAwaiter().GetResult();
			prefetch.taken = data[i % Batch];
			data[i % Batch] = default;
		}

		if ( prefetch.taken.Data is { } bytes ) Interlocked.Add( ref prefetch.pending, -bytes.Length );
		return prefetch.taken.Data;
	}

	// The bytes about to be loaded (GameResource.TryLoadFromData): what was parsed of them, when they're the ones the served load took, for LoadFromJson to take
	public static void HandOver( Span<byte> data )
	{
		handedOver = null;
		if ( serving.Prefetch is not { } prefetch || prefetch.taken.Data is not { } bytes || data.Length != bytes.Length || !Unsafe.AreSame( ref MemoryMarshal.GetReference( data ), ref MemoryMarshal.GetArrayDataReference( bytes ) ) ) return;
		handedOver = prefetch.taken.Parsed;
		prefetch.taken = default;
	}

	public static JsonObject TakeHandedOver()
	{
		var parsed = handedOver;
		handedOver = null;
		return parsed;
	}

	public static bool ParsesAs( JsonNodeOptions nodeOptions, JsonDocumentOptions documentOptions ) => nodeOptions.Equals( NodeOptions ) && documentOptions.Equals( DocumentOptions );

	void Start( int batch )
	{
		if ( batch >= batches.Length || batches[batch] is not null ) return;

		var start = batch * Batch;
		var count = Math.Min( Batch, files.Length - start );
		batches[batch] = Task.Run( () =>
		{
			var data = new (byte[], JsonObject)[count];
			Parallel.For( 0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
			{
				if ( !early.Contains( files[start + i] ) ) data[i] = Read( files[start + i] );
			} );
			return data;
		} );
	}

	(byte[] Data, JsonObject Parsed) Read( string file )
	{
		try
		{
			using var stream = fileSystem.OpenRead( file );
			var bytes = new byte[stream.Length];
			stream.ReadExactly( bytes );
			Interlocked.Add( ref pending, bytes.Length );
			return (bytes, Upgrade( file, Parse( bytes ) ));
		}
		catch ( Exception e ) when ( e is not OutOfMemoryException ) { return default; }
	}

	JsonObject Upgrade( string file, JsonObject parsed )
	{
		if ( parsed is null || !upgradedAhead.TryGetValue( System.IO.Path.GetExtension( file ), out var type ) ) return parsed;
		try
		{
			var version = (int)(parsed["__version"] ?? 0);
			JsonUpgrader.Upgrade( version, parsed, type );
			if ( (int)(parsed["__version"] ?? 0) == version ) return parsed;

			// Upgraded here, so not again where it's loaded: one that threw stopped the rest, here as there
			parsed["__version"] = int.MaxValue;
			return ParseJson( JsonSerializer.SerializeToUtf8Bytes( parsed, options ) );
		}
		catch ( Exception e ) when ( e is not OutOfMemoryException ) { return null; }
	}

	// What fails to parse here fails again where the load parses it, which reports it
	static JsonObject Parse( byte[] bytes )
	{
		try { return ParseJson( bytes ); }
		catch ( Exception e ) when ( e is not OutOfMemoryException ) { return null; }
	}

	// Not for invalid UTF-8, which the string LoadFromJson is given has replaced, where reading the bytes' values would throw
	static JsonObject ParseJson( ReadOnlySpan<byte> data )
	{
		if ( !System.Text.Unicode.Utf8.IsValid( data ) ) return null;
		if ( data.StartsWith( "\uFEFF"u8 ) ) data = data[3..];
		return JsonNode.Parse( data, NodeOptions, DocumentOptions ) as JsonObject;
	}
}

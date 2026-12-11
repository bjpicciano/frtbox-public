using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace Sandbox;

// The loader reads a game's resources a little ahead of the main thread, which loads them in order (ResourceLoader.CompiledResources): what it reads is parsed here on other threads, so the main thread's load takes it parsed.
// Only the load the loader serves those bytes to takes what was parsed of them (Serve). Any other load parses as it would have.
internal static class ResourcePrefetch
{
	// The main thread waits on the next one it loads, and the reader is a single thread: a few at a time keep up with both
	const int AtOnce = 4;

	// The engine's scene and prefab upgraders only rewrite JSON, so they run here: what one changed is written and parsed again, as deserializing it would have done, and the load takes it as just parsed
	static readonly Dictionary<string, Type> upgradedAhead = new( StringComparer.OrdinalIgnoreCase ) { [".scene"] = typeof( SceneFile ), [".prefab"] = typeof( PrefabFile ) };

	// As GameResource.LoadFromJson parses; what it's given is parsed there again where its options differ (ParsesAs)
	static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 512 };
	static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

	static readonly SemaphoreSlim atOnce = new( AtOnce );
	static readonly ConditionalWeakTable<byte[], Task<JsonObject>> parsing = new();

	// Only the loader's thread, and only while it loads those bytes: what runs between its loads isn't served
	[ThreadStatic] static byte[] serving;
	[ThreadStatic] static JsonObject handedOver;

	// On the loader's reader thread, for each file it read
	public static ResourceSystem.CompiledFile ParseAhead( string file, ResourceSystem.CompiledFile compiled )
	{
		if ( compiled.Data is not { } data ) return compiled;
		parsing.AddOrUpdate( data, Task.Run( async () =>
		{
			await atOnce.WaitAsync();
			try { return Upgrade( file, Parse( data ) ); }
			finally { atOnce.Release(); }
		} ) );
		return compiled;
	}

	// The loader's own load of these bytes, until it's done
	public static Served Serve( byte[] data )
	{
		serving = data;
		return default;
	}

	public readonly struct Served : IDisposable
	{
		public void Dispose()
		{
			serving = null;
			handedOver = null;
		}
	}

	// The bytes about to be loaded (GameResource.TryLoadFromData): what was parsed of them, when they're the ones being served, for LoadFromJson to take
	public static void HandOver( Span<byte> data )
	{
		handedOver = null;
		if ( serving is not { } bytes || data.Length != bytes.Length || !Unsafe.AreSame( ref MemoryMarshal.GetReference( data ), ref MemoryMarshal.GetArrayDataReference( bytes ) ) ) return;
		if ( !parsing.TryGetValue( bytes, out var parsed ) ) return;
		parsing.Remove( bytes );
		handedOver = parsed.GetAwaiter().GetResult();
	}

	public static JsonObject TakeHandedOver()
	{
		var parsed = handedOver;
		handedOver = null;
		return parsed;
	}

	public static bool ParsesAs( JsonNodeOptions nodeOptions, JsonDocumentOptions documentOptions ) => nodeOptions.Equals( NodeOptions ) && documentOptions.Equals( DocumentOptions );

	static JsonObject Upgrade( string file, JsonObject parsed )
	{
		if ( parsed is null || !upgradedAhead.TryGetValue( System.IO.Path.GetExtension( file.EndsWith( "_c" ) ? file[..^2] : file ), out var type ) ) return parsed;
		try
		{
			var version = (int)(parsed["__version"] ?? 0);
			JsonUpgrader.Upgrade( version, parsed, type );
			if ( (int)(parsed["__version"] ?? 0) == version ) return parsed;

			// Upgraded here, so not again where it's loaded: one that threw stopped the rest, here as there
			parsed["__version"] = int.MaxValue;
			return ParseJson( JsonSerializer.SerializeToUtf8Bytes( parsed, Json.options ) );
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

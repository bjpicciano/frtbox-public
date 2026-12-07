using System.Text.Json.Nodes;

namespace Frtbox;

// Loading from source imports rather than maps a file, so a scene's models and materials are asked for together before its components load them one at a time on the main thread.
internal static class ScenePrefetch
{
	public static void Start( SceneFile scene )
	{
		if ( Application.IsShuttingDown ) return;
		foreach ( var path in FilesOf( scene ) )
		{
			var manifest = NativeEngine.g_pResourceSystem.LoadResourceInManifest( path );
			if ( !manifest.IsNull ) NativeEngine.g_pResourceSystem.DestroyResourceManifest( manifest );
		}
	}

	internal static IReadOnlyCollection<string> FilesOf( SceneFile scene )
	{
		var files = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		if ( scene is null ) return files;
		var prefabs = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var json in scene.GameObjects ?? [] ) Collect( json, files, prefabs );
		if ( scene.SceneProperties is { } properties ) Collect( properties, files, prefabs );
		return files;
	}

	static void Collect( JsonNode node, HashSet<string> files, HashSet<string> prefabs )
	{
		switch ( node )
		{
			case JsonObject o:
				foreach ( var (_, value) in o ) Collect( value, files, prefabs );
				break;
			case JsonArray a:
				foreach ( var value in a ) Collect( value, files, prefabs );
				break;
			case JsonValue v when v.TryGetValue<string>( out var text ):
				if ( text.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) || text.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) ) files.Add( text );
				else if ( text.EndsWith( ".prefab", StringComparison.OrdinalIgnoreCase ) && prefabs.Add( text ) && PrefabFile.Load( text )?.RootObject is { } root )
					Collect( root, files, prefabs );
				break;
		}
	}
}

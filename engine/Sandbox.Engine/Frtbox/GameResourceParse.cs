using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sandbox;

public abstract partial class GameResource
{
	// The editor's LastSavedSourceHash of a resource loaded from its source (ResourceSystem.LoadedSourceHash)
	internal int? LoadedJsonHash => _jsonHash;

	// What ResourcePrefetch parsed of the bytes being loaded, when it parsed them as LoadFromJson would
	static JsonNode ParsedAhead( JsonNodeOptions nodeOptions, JsonDocumentOptions documentOptions )
		=> ResourcePrefetch.TakeHandedOver() is { } parsed && ResourcePrefetch.ParsesAs( nodeOptions, documentOptions ) ? parsed : null;

	// JSON its type's OnJsonDeserialize can't write into keeps its nodes as clones (Json.DeserializeToObject), unless an upgrade writes into it first (JsonUpgrade)
	JsonNode KeepAsParsed( JsonNode node )
	{
		if ( node is JsonObject jso && !ChangesJsonOnDeserialize( GetType() ) ) Json.KeepAsParsed( jso );
		return node;
	}

	static readonly ConditionalWeakTable<Type, object> changesJson = new();

	// Any override may write into the JSON, but a scene file's own only reads it (SceneFileKept)
	static bool ChangesJsonOnDeserialize( Type type ) => (bool)changesJson.GetValue( type, static t =>
		t.GetMethod( nameof( OnJsonDeserialize ), BindingFlags.Instance | BindingFlags.NonPublic, [typeof( JsonObject )] )?.DeclaringType is { } declared && declared != typeof( GameResource ) && declared != typeof( SceneFile ) );
}

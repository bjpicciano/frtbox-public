using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace Sandbox;

public static partial class Json
{
	static readonly ConditionalWeakTable<JsonObject, object> keptAsParsed = new();

	// JSON just parsed from a file and changed by nothing since: the next DeserializeToObject of it keeps its nodes as clones (GameResource.KeepAsParsed)
	internal static void KeepAsParsed( JsonObject root ) => keptAsParsed.AddOrUpdate( root, null );

	internal static void ChangedSinceParsed( JsonObject root ) => keptAsParsed.Remove( root );

	static bool TakeAsParsed( JsonObject root ) => keptAsParsed.Remove( root );

	// A node kept as a node (a prefab's root, a scene's objects) is the clone deserializing would give, without writing it out and parsing it again, when what it was parsed from holds only JSON's own values (a value set from code, an int or a Guid, would stay one, where the round trip made it JSON)
	static object CloneAsDeserialized( JsonNode value, Type type )
	{
		if ( value?.Options?.PropertyNameCaseInsensitive != options.PropertyNameCaseInsensitive ) return null;
		if ( typeof( JsonNode ).IsAssignableFrom( type ) && type.IsInstanceOfType( value ) ) return value.DeepClone();
		if ( !type.IsArray || type.GetElementType() is not { } element || !typeof( JsonNode ).IsAssignableFrom( element ) || value is not JsonArray array ) return null;
		if ( array.Any( x => x is not null && !element.IsInstanceOfType( x ) ) ) return null;

		var cloned = Array.CreateInstance( element, array.Count );
		for ( int i = 0; i < array.Count; i++ ) cloned.SetValue( array[i]?.DeepClone(), i );
		return cloned;
	}
}

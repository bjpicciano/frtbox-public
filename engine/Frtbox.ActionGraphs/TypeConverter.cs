using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Facepunch.ActionGraphs;

// Not inert: the engine uses this for every Type in scenes and resources.
// Plain types are written as s&box writes them; the array and generic forms are our own, as the MIT source doesn't show s&box's.
public sealed class TypeConverter : JsonConverter<Type>
{
	private const string ArrayKey = "Array";
	private const string RankKey = "Rank";
	private const string GenericKey = "Generic";
	private const string ArgumentsKey = "Arguments";

	public ITypeLoader TypeLoader { get; }

	public TypeConverter( ITypeLoader typeLoader )
	{
		TypeLoader = typeLoader;
	}

	public override bool CanConvert( Type typeToConvert ) => typeof( Type ).IsAssignableFrom( typeToConvert );

	public override Type? Read( ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options )
	{
		if ( reader.TokenType == JsonTokenType.String )
		{
			return FromIdentifier( reader.GetString()! );
		}

		return Read( JsonNode.Parse( ref reader ) );
	}

	private Type? Read( JsonNode? node )
	{
		switch ( node )
		{
			case null:
				return null;

			case JsonValue value when value.TryGetValue<string>( out var identifier ):
				return FromIdentifier( identifier );

			case JsonObject obj when obj.ContainsKey( ArrayKey ):
				{
					var element = Read( obj[ArrayKey] ) ?? throw new JsonException( "Array type has no element type." );
					var rank = obj[RankKey] is JsonValue rankValue && rankValue.TryGetValue<int>( out var r ) ? r : (int?)null;

					return TypeLoader.MakeArrayType( element, rank );
				}

			case JsonObject obj when obj.ContainsKey( GenericKey ):
				{
					var definition = Read( obj[GenericKey] ) ?? throw new JsonException( "Generic type has no definition." );
					var arguments = obj[ArgumentsKey] is JsonArray array
						? array.Select( x => Read( x ) ?? throw new JsonException( "Generic type argument is null." ) ).ToArray()
						: Type.EmptyTypes;

					return TypeLoader.MakeGenericType( definition, arguments );
				}

			default:
				throw new JsonException( $"Expected a type, got: {node.ToJsonString()}" );
		}
	}

	// A type that isn't loaded reads as null, as s&box reads it: what holds it is dropped where it's used (a movie track whose component is gone), not the whole document
	private Type? FromIdentifier( string identifier )
	{
		try
		{
			return TypeLoader.TypeFromIdentifier( identifier );
		}
		catch ( Exception e ) when ( e is not JsonException )
		{
			return null;
		}
	}

	public override void Write( Utf8JsonWriter writer, Type value, JsonSerializerOptions options )
	{
		if ( value.IsArray )
		{
			writer.WriteStartObject();
			writer.WritePropertyName( ArrayKey );
			Write( writer, value.GetElementType()!, options );

			if ( !value.IsSZArray )
			{
				writer.WriteNumber( RankKey, value.GetArrayRank() );
			}

			writer.WriteEndObject();
			return;
		}

		if ( value.IsConstructedGenericType )
		{
			writer.WriteStartObject();
			writer.WriteString( GenericKey, TypeLoader.TypeToIdentifier( value.GetGenericTypeDefinition() ) );
			writer.WriteStartArray( ArgumentsKey );

			foreach ( var argument in value.GetGenericArguments() )
			{
				Write( writer, argument, options );
			}

			writer.WriteEndArray();
			writer.WriteEndObject();
			return;
		}

		writer.WriteStringValue( TypeLoader.TypeToIdentifier( value ) );
	}
}

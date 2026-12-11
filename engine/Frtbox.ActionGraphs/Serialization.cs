using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Facepunch.ActionGraphs;

public enum DeserializeMode
{
	Enabled,

	DisabledThrow,

	DisabledReturnNull
}

public interface IActionGraphCache
{
	bool TryGetValue( Guid guid, [System.Diagnostics.CodeAnalysis.NotNullWhen( true )] out ActionGraph? graph );
}

// The graphs read while it was the serialization options' cache, by their id, for a graph that names one to be read back as it (the engine's TrustedGraphConverterFactory)
public sealed class ActionGraphCache : IActionGraphCache
{
	private readonly HashSet<Guid> _guids = new();
	private readonly Dictionary<Guid, ActionGraph> _graphs = new();
	private readonly Lock _lock = new();

	public IReadOnlyCollection<Guid> Guids
	{
		get
		{
			lock ( _lock ) return _guids.ToArray();
		}
	}

	internal void Add( Guid guid )
	{
		lock ( _lock ) _guids.Add( guid );
	}

	internal void Add( ActionGraph graph )
	{
		lock ( _lock ) _graphs[graph.Guid] = graph;
	}

	public bool TryGetValue( Guid guid, [System.Diagnostics.CodeAnalysis.NotNullWhen( true )] out ActionGraph? graph )
	{
		lock ( _lock ) return _graphs.TryGetValue( guid, out graph );
	}

	public void Clear()
	{
		lock ( _lock )
		{
			_guids.Clear();
			_graphs.Clear();
		}
	}
}

public sealed record SerializationOptions(
	ActionGraphCache? Cache = null,
	bool WriteCacheReferences = false,
	bool ForceUpdateCached = false,
	ISourceLocation? SourceLocation = null,
	InputDefinition? ImpliedTarget = null,
	DeserializeMode DeserializeMode = DeserializeMode.Enabled )
{
	public IReadOnlyDictionary<Guid, Guid>? GuidMap { get; init; }
}

partial class ActionGraph
{
	[ThreadStatic] private static SerializationOptions? _serializationOptions;
	[ThreadStatic] private static InputDefinition? _target;

	private static readonly SerializationOptions DefaultSerializationOptions = new();

	public static SerializationOptions SerializationOptions => _serializationOptions ?? DefaultSerializationOptions;

	public static InputDefinition? Target => _target;

	public static SerializationOptionsScope PushSerializationOptions( SerializationOptions options )
	{
		var scope = new SerializationOptionsScope( _serializationOptions );
		_serializationOptions = options;
		return scope;
	}

	[ThreadStatic] private static bool _makeGuidsUnique;

	public static bool MakeGuidsUnique => _makeGuidsUnique;

	public static MakeGuidsUniqueScope PushMakeGuidsUnique( bool value )
	{
		var scope = new MakeGuidsUniqueScope( _makeGuidsUnique );
		_makeGuidsUnique = value;
		return scope;
	}

	public readonly struct MakeGuidsUniqueScope : IDisposable
	{
		private readonly bool _previous;

		internal MakeGuidsUniqueScope( bool previous ) => _previous = previous;

		public void Dispose() => _makeGuidsUnique = _previous;
	}

	public static TargetScope PushTarget( InputDefinition? target )
	{
		var scope = new TargetScope( _target );
		_target = target;
		return scope;
	}

	public readonly struct SerializationOptionsScope : IDisposable
	{
		private readonly SerializationOptions? _previous;

		internal SerializationOptionsScope( SerializationOptions? previous ) => _previous = previous;

		public void Dispose() => _serializationOptions = _previous;
	}

	public readonly struct TargetScope : IDisposable
	{
		private readonly InputDefinition? _previous;

		internal TargetScope( InputDefinition? previous ) => _previous = previous;

		public void Dispose() => _target = _previous;
	}

	internal static JsonNode? ReadSource( ref Utf8JsonReader reader )
	{
		var options = SerializationOptions;

		if ( options.DeserializeMode == DeserializeMode.DisabledThrow )
		{
			throw new Exception( "Action graph deserialization is disabled in this context." );
		}

		if ( options.DeserializeMode == DeserializeMode.DisabledReturnNull )
		{
			reader.Skip();
			return null;
		}

		var node = JsonNode.Parse( ref reader );

		if ( MakeGuidsUnique ) GiveFreshGuids( node );

		RecordInCache( node );
		ActionGraphSupport.ReportGraphFound( options.SourceLocation );

		return node;
	}

	// The editor asks for this when pasting a copied property, so a scene doesn't end up with two graphs sharing one id.
	private static void GiveFreshGuids( JsonNode? node )
	{
		foreach ( var graph in node is JsonArray array ? array.OfType<JsonObject>() : node is JsonObject obj ? new[] { obj } : [] )
		{
			if ( ReadGuid( graph ) is not null ) graph["__guid"] = Guid.NewGuid().ToString();
		}
	}

	// Cloning gives every __guid in the copied JSON a fresh value except these, so a clone's graphs keep their ids.
	private static void RecordInCache( JsonNode? node )
	{
		if ( SerializationOptions.Cache is not { } cache ) return;

		if ( node is JsonArray array )
		{
			foreach ( var item in array )
			{
				if ( ReadGuid( item ) is { } guid ) cache.Add( guid );
			}
		}
		else if ( ReadGuid( node ) is { } guid )
		{
			cache.Add( guid );
		}
	}

	internal static void WriteSource( Utf8JsonWriter writer, JsonNode source, JsonSerializerOptions options )
	{
		RecordInCache( source );
		source.WriteTo( writer, options );
	}
}

public static class ActionGraphJsonExtensions
{
	public static void AddActionGraphConverters( this JsonSerializerOptions options, Func<NodeLibrary> getNodeLibrary )
	{
		options.Converters.Add( new ActionGraphConverter( getNodeLibrary ) );
		options.Converters.Add( new DelegateConverterFactory( getNodeLibrary ) );
	}
}

internal sealed class ActionGraphConverter( Func<NodeLibrary> getNodeLibrary ) : JsonConverter<ActionGraph>
{
	public override ActionGraph? Read( ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options )
	{
		var source = ActionGraph.ReadSource( ref reader );
		if ( source is null && ActionGraph.SerializationOptions.DeserializeMode == DeserializeMode.DisabledReturnNull ) return null;
		return new( getNodeLibrary(), source, ActionGraph.SerializationOptions.SourceLocation );
	}

	public override void Write( Utf8JsonWriter writer, ActionGraph value, JsonSerializerOptions options ) =>
		ActionGraph.WriteSource( writer, value.SavedSource, options );
}

internal sealed class DelegateConverterFactory( Func<NodeLibrary> getNodeLibrary ) : JsonConverterFactory
{
	public override bool CanConvert( Type typeToConvert ) =>
		IsGraphDelegate( typeToConvert ) || typeof( Delegate ).IsAssignableFrom( typeToConvert ) && !typeToConvert.IsAbstract
		&& typeToConvert != typeof( Delegate ) && typeToConvert != typeof( MulticastDelegate );

	public override JsonConverter CreateConverter( Type typeToConvert, JsonSerializerOptions options ) => IsGraphDelegate( typeToConvert )
		? (JsonConverter)Activator.CreateInstance( typeof( GraphDelegateConverter<> ).MakeGenericType( typeToConvert.GetGenericArguments() ), getNodeLibrary )!
		: (JsonConverter)Activator.CreateInstance( typeof( DelegateConverter<> ).MakeGenericType( typeToConvert ), getNodeLibrary )!;

	private static bool IsGraphDelegate( Type type ) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof( ActionGraphDelegate<> );
}

internal sealed class GraphDelegateConverter<T>( Func<NodeLibrary> getNodeLibrary ) : JsonConverter<ActionGraphDelegate<T>>
	where T : Delegate
{
	public override ActionGraphDelegate<T>? Read( ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options )
	{
		var source = ActionGraph.ReadSource( ref reader );
		if ( source is null && ActionGraph.SerializationOptions.DeserializeMode == DeserializeMode.DisabledReturnNull ) return null;
		return new ActionGraph( getNodeLibrary(), source, ActionGraph.SerializationOptions.SourceLocation ).CreateDelegate<T>();
	}

	public override void Write( Utf8JsonWriter writer, ActionGraphDelegate<T> value, JsonSerializerOptions options ) =>
		ActionGraph.WriteSource( writer, value.Graph.SavedSource, options );
}

internal sealed class DelegateConverter<T>( Func<NodeLibrary> getNodeLibrary ) : JsonConverter<T>
	where T : Delegate
{
	public override T? Read( ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options )
	{
		var source = ActionGraph.ReadSource( ref reader );
		if ( source is null && ActionGraph.SerializationOptions.DeserializeMode == DeserializeMode.DisabledReturnNull ) return null;
		var location = ActionGraph.SerializationOptions.SourceLocation;

		// An array of graphs is a combined delegate: one part per graph, as a multicast delegate would be. Anything
		// else, including arrays holding something other than graphs, stays one delegate that saves its JSON whole.
		if ( source is JsonArray { Count: > 0 } array && array.All( x => x is JsonObject ) )
		{
			Delegate? combined = null;

			foreach ( var element in array )
			{
				var part = new ActionGraph( getNodeLibrary(), element, location ) { IsArrayElement = true };
				combined = Delegate.Combine( combined, part.CreateDelegate<T>().Delegate );
			}

			return (T)combined!;
		}

		return new ActionGraph( getNodeLibrary(), source, location ).CreateDelegate<T>().Delegate;
	}

	public override void Write( Utf8JsonWriter writer, T value, JsonSerializerOptions options )
	{
		var graphs = value.GetActionGraphInstances().Select( x => x.Graph ).ToArray();

		if ( graphs.Length == 0 )
		{
			// A plain C# delegate: there is no graph to save.
			writer.WriteNullValue();
			return;
		}

		if ( graphs is [{ IsArrayElement: false } single] )
		{
			ActionGraph.WriteSource( writer, single.SavedSource, options );
			return;
		}

		writer.WriteStartArray();

		foreach ( var graph in graphs )
		{
			// A part that was itself read as a whole array (see Read) is flattened into this one.
			if ( !graph.IsArrayElement && graph.Source is JsonArray parts )
			{
				foreach ( var part in parts )
				{
					if ( part is null ) writer.WriteNullValue();
					else ActionGraph.WriteSource( writer, part, options );
				}
			}
			else
			{
				ActionGraph.WriteSource( writer, graph.SavedSource, options );
			}
		}

		writer.WriteEndArray();
	}
}

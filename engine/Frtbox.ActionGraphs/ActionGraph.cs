using System.Text.Json.Nodes;

namespace Facepunch.ActionGraphs;

public interface ISourceLocation;

// ActionGraph is unsupported: a graph never runs and saves back the JSON it was loaded from unchanged.
public sealed partial class ActionGraph
{
	private static readonly IReadOnlyDictionary<string, InputDefinition> NoInputs = new Dictionary<string, InputDefinition>();
	private static readonly IReadOnlyDictionary<string, OutputDefinition> NoOutputs = new Dictionary<string, OutputDefinition>();
	private static readonly IReadOnlyDictionary<string, Variable> NoVariables = new Dictionary<string, Variable>();
	private static readonly IReadOnlyDictionary<int, Node> NoNodes = new Dictionary<int, Node>();

	private IReadOnlyDictionary<string, InputDefinition> _inputs = NoInputs;
	private IReadOnlyDictionary<string, OutputDefinition> _outputs = NoOutputs;

	internal JsonNode? Source { get; }

	internal bool IsArrayElement { get; init; }

	public NodeLibrary NodeLibrary { get; }

	public ISourceLocation? SourceLocation { get; set; }

	public Guid Guid { get; }

	// Metadata is read from the source JSON but edits are not written back: saving must reproduce the source exactly.

	// Kept in UserData, where the format keeps it
	public string? Title
	{
		get => UserData["Title"] is JsonValue value && value.TryGetValue<string>( out var title ) ? title : null;
		set
		{
			if ( value is null ) UserData.Remove( "Title" );
			else UserData["Title"] = value;
		}
	}
	public string? Description { get; set; }
	public string? Category { get; set; }
	public string? Icon { get; set; }
	public string[]? Tags { get; set; }

	public JsonObject UserData { get; }

	// A graph made in code has no source: it saves its id and user data, so it is read back as the same graph
	internal JsonNode SavedSource => Source ?? new JsonObject { ["__guid"] = Guid.ToString(), ["UserData"] = UserData.DeepClone() };

	public IReadOnlyDictionary<string, InputDefinition> Inputs => _inputs;
	public IReadOnlyDictionary<string, OutputDefinition> Outputs => _outputs;
	public IReadOnlyDictionary<string, Variable> Variables => NoVariables;
	public IReadOnlyDictionary<int, Node> Nodes => NoNodes;

	public IReadOnlyList<ValidationMessage> Messages => Array.Empty<ValidationMessage>();

	public bool HasErrors() => Messages.Any( x => x.IsError );

	private Node? _inputNode;
	private Node? _primaryOutputNode;
	private int _nextNodeId;

	public Node? InputNode => _inputNode ??= CreatePlaceholderNode( "input" );

	public Node? PrimaryOutputNode => _primaryOutputNode ??= CreatePlaceholderNode( "output" );

	public Node.Output? TargetOutput => InputNode!.Outputs[ParameterNames.Target];

	public ActionGraph( NodeLibrary nodeLibrary )
		: this( nodeLibrary, null )
	{
		ActionGraphSupport.ReportGraphCreated();
	}

	public static ActionGraph CreateEmpty( NodeLibrary nodeLibrary ) => new( nodeLibrary );

	internal ActionGraph( NodeLibrary nodeLibrary, JsonNode? source, ISourceLocation? sourceLocation = null )
	{
		SourceLocation = sourceLocation;
		NodeLibrary = nodeLibrary;
		Source = source;

		var obj = source as JsonObject;

		Guid = ReadGuid( source ) ?? Guid.NewGuid();
		Description = ReadString( obj, "Description" );
		Category = ReadString( obj, "Category" );
		Icon = ReadString( obj, "Icon" );
		Tags = obj?["Tags"] is JsonArray tags ? tags.Select( x => x?.ToString() ).OfType<string>().ToArray() : null;
		UserData = obj?["UserData"] is JsonObject userData ? (JsonObject)userData.DeepClone() : new JsonObject();

		if ( ReadGuid( source ) is not null && SerializationOptions.Cache is { } cache ) cache.Add( this );
	}

	internal static Guid? ReadGuid( JsonNode? node ) =>
		node is JsonObject obj && obj["__guid"] is JsonValue value && value.TryGetValue<string>( out var str ) && Guid.TryParse( str, out var guid )
			? guid
			: null;

	private static string? ReadString( JsonObject? obj, string key ) =>
		obj?[key] is JsonValue value && value.TryGetValue<string>( out var str ) ? str : null;

	public void SetParameters( IEnumerable<InputDefinition> inputs, IEnumerable<OutputDefinition> outputs )
	{
		_inputs = inputs.ToDictionary( x => x.Name );
		_outputs = outputs.ToDictionary( x => x.Name );
	}

	public void SetParameters( NodeBinding binding ) => SetParameters( binding.Inputs, binding.Outputs );

	public void AddRequiredNodes()
	{
	}

	public void ClearChanges()
	{
	}

	public Node AddNode( NodeDefinition definition ) => new( ++_nextNodeId, this, definition );

	public Node AddNode( string identifier ) => CreatePlaceholderNode( identifier );

	public Node AddNode( Delegate method ) => AddNode( NodeLibrary.CallMethod );

	private Node CreatePlaceholderNode( string identifier ) =>
		new( ++_nextNodeId, this, NodeLibrary.TryGetDefinition( identifier, out var definition )
			? definition!
			: new PlaceholderNodeDefinition( NodeLibrary, identifier ) );

	public IActionGraphDelegate CreateDelegate( Type delegateType, IReadOnlyDictionary<string, object?>? defaults = null ) =>
		InertDelegate.Create( this, delegateType, defaults );

	public ActionGraphDelegate<T> CreateDelegate<T>( IReadOnlyDictionary<string, object?>? defaults = null )
		where T : Delegate =>
		(ActionGraphDelegate<T>)InertDelegate.Create( this, typeof( T ), defaults );

	public static ActionGraphDelegate<T> CreateDelegate<T>( NodeLibrary nodeLibrary )
		where T : Delegate =>
		new ActionGraph( nodeLibrary ).CreateDelegate<T>();

	public override string ToString() => Title ?? $"ActionGraph {Guid}";
}

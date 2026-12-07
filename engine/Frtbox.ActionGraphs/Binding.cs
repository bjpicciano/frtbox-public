namespace Facepunch.ActionGraphs;

public sealed record BindingSurface(
	IReadOnlyDictionary<string, object?> Properties,
	IReadOnlyDictionary<string, Type> InputTypes,
	ActionGraph? ActionGraph = null )
{
	public static BindingSurface Empty { get; } = new(
		new Dictionary<string, object?>(),
		new Dictionary<string, Type>() );
}

public sealed record NodeBinding(
	DisplayInfo DisplayInfo,
	IReadOnlyList<PropertyDefinition> Properties,
	IReadOnlyList<InputDefinition> Inputs,
	IReadOnlyList<OutputDefinition> Outputs,
	IReadOnlyCollection<Attribute> Attributes )
{
	public sealed record ValidationMessage( object? Source, MessageLevel Level, string Value );

	public IReadOnlyList<ValidationMessage> Messages { get; init; } = Array.Empty<ValidationMessage>();

	public object? Target { get; init; }

	public static NodeBinding Create(
		DisplayInfo displayInfo,
		IReadOnlyList<PropertyDefinition>? properties = null,
		IReadOnlyList<InputDefinition>? inputs = null,
		IReadOnlyList<OutputDefinition>? outputs = null,
		IReadOnlyCollection<Attribute>? attributes = null ) =>
		new( displayInfo,
			properties ?? Array.Empty<PropertyDefinition>(),
			inputs ?? Array.Empty<InputDefinition>(),
			outputs ?? Array.Empty<OutputDefinition>(),
			attributes ?? Array.Empty<Attribute>() );

	public static NodeBinding FromDelegateType( Type delegateType, NodeLibrary nodeLibrary )
	{
		var invoke = delegateType.GetMethod( "Invoke" )
			?? throw new ArgumentException( $"'{delegateType}' is not a delegate type.", nameof( delegateType ) );

		var inputs = new List<InputDefinition> { InputDefinition.PrimarySignal() };
		inputs.AddRange( invoke.GetParameters()
			.Select( x => new InputDefinition( x.Name!, x.ParameterType, InputFlags.None, new DisplayInfo( x.Name! ) ) ) );

		var outputs = new List<OutputDefinition> { OutputDefinition.PrimarySignal() };
		if ( invoke.ReturnType != typeof( void ) )
		{
			outputs.Add( new OutputDefinition( ParameterNames.Result, invoke.ReturnType, OutputFlags.None, new DisplayInfo( "Result" ) ) );
		}

		return Create( new DisplayInfo( delegateType.Name ), inputs: inputs, outputs: outputs );
	}

	public NodeBinding With( params PropertyDefinition[] properties ) =>
		this with { Properties = Properties.With( properties ) };

	public NodeBinding Without( params PropertyDefinition[] properties ) =>
		this with { Properties = Properties.Without( properties ) };

	public NodeBinding With( params InputDefinition[] inputs ) =>
		this with { Inputs = Inputs.With( inputs ) };

	public NodeBinding Without( params InputDefinition[] inputs ) =>
		this with { Inputs = Inputs.Without( inputs ) };

	public NodeBinding With( params OutputDefinition[] outputs ) =>
		this with { Outputs = Outputs.With( outputs ) };

	public NodeBinding Without( params OutputDefinition[] outputs ) =>
		this with { Outputs = Outputs.Without( outputs ) };

	public NodeBinding With( params ValidationMessage[] messages ) =>
		this with { Messages = Messages.With( messages ) };
}

public static class BindingCollectionExtensions
{
	public static IReadOnlyList<T> With<T>( this IReadOnlyList<T> list, params T[] items ) =>
		list.Concat( items ).ToArray();

	public static IReadOnlyList<T> Without<T>( this IReadOnlyList<T> list, params T[] items ) =>
		list.Where( x => !items.Contains( x ) ).ToArray();

	public static IReadOnlyDictionary<string, TValue> With<TValue>( this IReadOnlyDictionary<string, TValue> dict, string key, TValue value )
	{
		var copy = dict.ToDictionary( x => x.Key, x => x.Value );
		copy[key] = value;
		return copy;
	}

	public static IReadOnlyDictionary<string, TValue> Without<TValue>( this IReadOnlyDictionary<string, TValue> dict, params string[] keys ) =>
		dict.Where( x => !keys.Contains( x.Key ) ).ToDictionary( x => x.Key, x => x.Value );
}

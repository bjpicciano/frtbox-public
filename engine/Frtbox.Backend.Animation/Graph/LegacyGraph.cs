using System;
using System.Collections.Generic;
using Frtbox.Backend.Bindings;
using NativeEngine;
using Sandbox;

namespace Frtbox.Backend.Animation;

internal abstract class LegacyGraph : NativeResource, IHAnimationGraph
{
	static readonly Dictionary<string, LegacyGraph> graphs = new( StringComparer.OrdinalIgnoreCase );

	readonly ParameterList list;
	readonly Dictionary<string, int> index = new( StringComparer.OrdinalIgnoreCase );

	protected LegacyGraph( string name, IReadOnlyList<GraphParameter> parameters )
	{
		Name = name;
		Parameters = parameters;
		for ( var i = 0; i < parameters.Count; i++ ) index.TryAdd( parameters[i].Name, i );
		list = new ParameterList( this );
	}

	public string Name { get; }
	public IReadOnlyList<GraphParameter> Parameters { get; }

	public int IndexOf( string name ) => name is not null && index.TryGetValue( name, out var i ) ? i : -1;

	public static LegacyGraph Find( string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		lock ( graphs )
		{
			if ( graphs.Count == 0 ) Register( CitizenGraph.Instance, CitizenGraph.ResourceNames );
			return graphs.TryGetValue( name.Replace( '\\', '/' ), out var g ) ? g : null;
		}
	}

	static void Register( LegacyGraph graph, IEnumerable<string> names )
	{
		foreach ( var name in names ) graphs[name] = graph;
	}

	public abstract GraphState CreateState( AnimatedModelData model );

	string IHAnimationGraph.GetResourceName() => Name;
	IIAnimParameterList IHAnimationGraph.GetParameterList() => list;

	sealed class ParameterList( LegacyGraph graph ) : NativeObject, IIAnimParameterList
	{
		int IIAnimParameterList.Count() => graph.Parameters.Count;
		IIAnimParameter IIAnimParameterList.GetParameter( int i ) => (uint)i < (uint)graph.Parameters.Count ? graph.Parameters[i] : null;
		IIAnimParameter IIAnimParameterList.GetParameter( string name ) => graph.IndexOf( name ) is var i and >= 0 ? graph.Parameters[i] : null;
	}
}

internal abstract class GraphState
{
	readonly ParameterValue[] values;

	protected GraphState( LegacyGraph graph )
	{
		Graph = graph;
		values = new ParameterValue[graph.Parameters.Count];
		for ( var i = 0; i < values.Length; i++ ) values[i] = new ParameterValue( graph.Parameters[i] );
	}

	public LegacyGraph Graph { get; }

	public ParameterValue Parameter( int i ) => (uint)i < (uint)values.Length ? values[i] : null;
	public ParameterValue Parameter( string name ) => Parameter( Graph.IndexOf( name ) );

	public float Float( string name ) => Parameter( name ) is { } p && p.Value.TryConvertTo( AnimParamType.Float, out var v ) ? (float)v : 0;
	public bool Bool( string name ) => Parameter( name ) is { } p && p.Value.TryConvertTo( AnimParamType.Bool, out var v ) && (bool)v;
	public int Int( string name ) => Parameter( name ) is { } p && p.Value.TryConvertTo( AnimParamType.Int, out var v ) ? (int)v : 0;
	public Vector3 Vector( string name ) => Parameter( name ) is { Value.Type: AnimParamType.Vector } p ? (Vector3)p.Value : Vector3.Zero;
	public Rotation RotationValue( string name ) => Parameter( name ) is { Value.Type: AnimParamType.Rotation } p ? (Rotation)p.Value : global::Rotation.Identity;

	public void ResetParameters()
	{
		foreach ( var v in values ) v.Value = v.Definition.Default;
	}

	public void ResetTriggers()
	{
		foreach ( var v in values )
			if ( v.Definition.AutoReset ) v.Value = v.Definition.Default;
	}

	public abstract void Evaluate( float dt, Span<Transform> local );
}

internal sealed class GraphParameter : NativeObject, IIAnimParameter
{
	public GraphParameter( string name, AnimVariant @default, string[] options = null, bool autoReset = false, AnimVariant min = default, AnimVariant max = default )
	{
		Name = name;
		Default = @default;
		Options = options ?? [];
		AutoReset = autoReset;
		// A range given or not, it has the parameter's type (managed code reads it as that type): an enum's runs over its options
		Min = min.Type != AnimParamType.Unknown ? min : Typed( @default.Type, 0 );
		Max = max.Type != AnimParamType.Unknown ? max : Typed( @default.Type, @default.Type == AnimParamType.Enum ? Math.Max( Options.Length - 1, 0 ) : 0 );
	}

	static AnimVariant Typed( AnimParamType type, int value ) => type switch
	{
		AnimParamType.Bool => value != 0,
		AnimParamType.Enum => (byte)value,
		AnimParamType.Int => value,
		AnimParamType.Float => (float)value,
		AnimParamType.Vector => new Vector3( value ),
		AnimParamType.Rotation => global::Rotation.Identity,
		_ => default,
	};

	public string Name { get; }
	public AnimVariant Default { get; }
	public AnimVariant Min { get; }
	public AnimVariant Max { get; }
	public string[] Options { get; }
	public bool AutoReset { get; }
	public AnimParamType Type => Default.Type;

	public static GraphParameter Float( string name, float value = 0 ) => new( name, value );
	public static GraphParameter Bool( string name, bool value = false ) => new( name, value );
	public static GraphParameter Trigger( string name ) => new( name, false, autoReset: true );
	public static GraphParameter Int( string name, int value = 0 ) => new( name, value );
	public static GraphParameter Vector( string name, Vector3 value = default ) => new( name, value );
	public static GraphParameter Rotation( string name ) => new( name, global::Rotation.Identity );
	public static GraphParameter Enum( string name, params string[] options ) => new( name, (byte)0, options );

	string IIAnimParameter.GetName() => Name;
	AnimParamType IIAnimParameter.GetParameterType() => Type;
	AnimVariant IIAnimParameter.GetDefaultValue() => Default;
	AnimVariant IIAnimParameter.GetMinValue() => Min;
	AnimVariant IIAnimParameter.GetMaxValue() => Max;
	int IIAnimParameter.GetNumOptionNames() => Options.Length;
	string IIAnimParameter.GetOptionName( int i ) => (uint)i < (uint)Options.Length ? Options[i] : null;
}

internal sealed class ParameterValue( GraphParameter definition ) : NativeObject, IIAnimParameterInstance
{
	public GraphParameter Definition { get; } = definition;
	public AnimVariant Value { get; set; } = definition.Default;

	string IIAnimParameterInstance.GetName() => Definition.Name;
	AnimVariant IIAnimParameterInstance.GetValue() => Value;
	AnimParamType IIAnimParameterInstance.GetParameterType() => Definition.Type;
	bool IIAnimParameterInstance.IsAutoReset() => Definition.AutoReset;

	void IIAnimParameterInstance.SetValue( AnimVariant value )
	{
		if ( value.TryConvertTo( Definition.Type, out var converted ) ) Value = converted;
	}
}

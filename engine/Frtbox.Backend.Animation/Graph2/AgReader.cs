using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Sandbox;
using Sandbox.Animation;

namespace Frtbox.Backend.Animation.Graph2;

// A client has no editor: graphs are compiled from source here as the editor's compiler (game/editor/AnimGraph/Code/Core/Compiler.cs) compiles them
internal sealed class AgReader
{
	readonly GraphDefinition definition;
	readonly JsonObject source;
	readonly Dictionary<string, int> parameterById = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<(Scope, string), object> emitted = [];
	int nextIndex;

	sealed record TransitionContext( StateMachineNode Machine, int SourceState, float Duration, ValueNode DurationOverride );
	TransitionContext transition;

	sealed class Scope
	{
		public Dictionary<string, JsonObject> Nodes { get; } = new( StringComparer.OrdinalIgnoreCase );
		public Scope Outer { get; init; }
		public JsonObject Owner { get; init; }
		public JsonArray All { get; init; }
	}

	AgReader( string name, JsonObject source )
	{
		this.source = source;
		definition = new GraphDefinition
		{
			Name = name ?? "",
			ModelName = (string)source["Model"] ?? "",
			SkeletonName = (string)source["Skeleton"] ?? "",
		};
	}

	public static GraphDefinition Read( string name, string json )
	{
		var root = JsonNode.Parse( json ) as JsonObject ?? throw new FormatException( "an animation graph is a JSON object" );
		var version = (int?)root["Version"] ?? 1;
		if ( version != 1 ) throw new FormatException( $"animation graph version {version} isn't supported" );
		return new AgReader( name, root ).Run();
	}

	GraphDefinition Run()
	{
		ReadParameters();
		var scope = ScopeOf( source, null, null );
		var output = Find( scope, "PoseResultNode" );
		definition.Root = output is null ? Reference() : Pose( scope, output["Pose"] );
		return definition;
	}

	void ReadParameters()
	{
		if ( source["parameters"] is not JsonArray parameters ) return;
		foreach ( var p in parameters.OfType<JsonObject>() )
		{
			var name = (string)p["Name"];
			if ( string.IsNullOrWhiteSpace( name ) || definition.ParameterIndex( name ) >= 0 ) continue;
			if ( Kind( (string)p["Type"] ) is not { } kind ) continue;

			var min = (float?)p["Min"] ?? 0;
			var max = (float?)p["Max"] ?? 0;
			definition.Parameters.Add( new GraphParameterInfo( name, kind )
			{
				DefaultBool = (bool?)p["RuntimeDefaultBool"] ?? false,
				DefaultFloat = (float?)p["RuntimeDefaultFloat"] ?? 0,
				DefaultId = (string)p["RuntimeDefaultID"] ?? "",
				DefaultVector = ParseVector( (string)p["RuntimeDefaultVector"] ),
				Min = max > min ? min : 0,
				Max = max > min ? max : 0,
				Options = (p["ResolvedOptions"] as JsonArray)?.Select( x => (string)x ).Where( x => x is not null ).ToArray() ?? [],
			} );

			if ( (string)p["Identifier"] is { } id ) parameterById[id] = definition.Parameters.Count - 1;
		}
	}

	static GraphValueKind? Kind( string type ) => type?.ToLowerInvariant() switch
	{
		"bool" => GraphValueKind.Bool,
		"float" => GraphValueKind.Float,
		"id" => GraphValueKind.Id,
		"vector" => GraphValueKind.Vector,
		"target" => GraphValueKind.Target,
		_ => null,
	};

	static Vector3 ParseVector( string text )
	{
		var parts = (text ?? "").Split( ',' );
		if ( parts.Length != 3 ) return Vector3.Zero;
		static float F( string s ) => float.TryParse( s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : 0;
		return new Vector3( F( parts[0] ), F( parts[1] ), F( parts[2] ) );
	}

	static Scope ScopeOf( JsonObject graph, Scope outer, JsonObject owner )
	{
		var nodes = graph?["nodes"] as JsonArray ?? [];
		var scope = new Scope { Outer = outer, Owner = owner, All = nodes };
		foreach ( var node in nodes.OfType<JsonObject>() )
			if ( (string)node["Identifier"] is { } id ) scope.Nodes[id] = node;
		return scope;
	}

	static JsonObject Find( Scope scope, string type ) => scope.All.OfType<JsonObject>().FirstOrDefault( n => (string)n["_class"] == type );

	static JsonObject Connected( Scope scope, JsonNode input ) =>
		(string)input?["Identifier"] is { } id && scope.Nodes.TryGetValue( id, out var node ) ? node : null;

	PoseNode Reference() => new ReferencePoseNode { Index = nextIndex++ };

	void Unsupported( string type ) => definition.Unsupported.Add( type ?? "(no type)" );

	PoseNode Pose( Scope scope, JsonNode input )
	{
		var node = Connected( scope, input );
		return node is null ? null : Pose( scope, node );
	}

	PoseNode Pose( Scope scope, JsonObject node )
	{
		var type = (string)node["_class"];
		var key = (scope, (string)node["Identifier"] ?? "");
		if ( emitted.TryGetValue( key, out var done ) && done is PoseNode cached ) return cached;

		PoseNode pose = type switch
		{
			"PoseResultNode" => Pose( scope, node["Pose"] ) ?? Reference(),
			"ReferencePoseNode" => Reference(),
			"AnimationClipNode" => Clip( scope, node ),
			"Blend1DNode" => Blend1D( scope, node ),
			"LayerBlendNode" => Layers( scope, node ),
			"PoseGroupNode" => Group( scope, node ),
			"GroupInputNode" => GroupInput( scope, node ) as PoseNode ?? Reference(),
			"StateMachineNode" => StateMachine( scope, node ),
			"IDBasedSelectorNode" or "IDBasedAnimationClipSelectorNode" => IdSelector( scope, node ),
			"ExternalReferencedGraphNode" => External( scope, node ),
			// A layer node outside a layer blend compiles to a reference pose in the editor too
			"LocalLayerNode" or "StateMachineLayerNode" => Reference(),
			_ => null,
		};

		if ( pose is null )
		{
			Unsupported( type );
			pose = Reference();
		}

		if ( pose.Index < 0 ) pose.Index = nextIndex++;
		emitted[key] = pose;
		return pose;
	}

	PoseNode Clip( Scope scope, JsonObject node )
	{
		var data = node["DefaultVariationData"] as JsonObject;
		var clip = (string)data?["AnimationName"] ?? (string)node["AnimationName"];
		if ( string.IsNullOrWhiteSpace( clip ) ) return Reference();
		if ( !definition.Clips.Contains( clip, StringComparer.OrdinalIgnoreCase ) ) definition.Clips.Add( clip );

		return new ClipNode
		{
			Clip = clip,
			Looping = (bool?)node["Loop"] ?? true,
			Speed = (float?)data?["SpeedMultiplier"] ?? 1,
			PlayInReverse = Value( scope, node["PlayInReverse"] ),
			ResetTime = Value( scope, node["ResetTime"] ),
			Tags = (node["GraphEvents"] as JsonArray)?.Select( x => (string)x ).Where( x => !string.IsNullOrWhiteSpace( x ) ).ToArray() ?? [],
		};
	}

	PoseNode Blend1D( Scope scope, JsonObject node )
	{
		var points = (node["Points"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
		var values = points.Select( p => (float?)p["Value"] ?? 0 ).ToList();
		if ( points.Count < 2 || values.Distinct().Count() != values.Count ) return Reference();

		var sources = points.Select( p =>
		{
			var inner = ScopeOf( p["Graph"] as JsonObject, scope, null );
			var output = Find( inner, "PoseResultNode" );
			return output is null ? Reference() : Pose( inner, output );
		} ).ToList();

		var sorted = values.Select( ( v, i ) => (Index: i, Value: v) ).OrderBy( x => x.Value ).ToList();
		var ranges = new List<(int, int, float, float)>();
		for ( var i = 0; i < sorted.Count - 1; i++ ) ranges.Add( (sorted[i].Index, sorted[i + 1].Index, sorted[i].Value, sorted[i + 1].Value) );

		return new Blend1DNode
		{
			Parameter = Value( scope, node["Parameter"] ) ?? new ConstValue(),
			Sources = sources,
			Ranges = ranges,
			Looping = (bool?)node["Loop"] ?? true,
		};
	}

	PoseNode Layers( Scope scope, JsonObject node )
	{
		var basePose = Pose( scope, node["Base"] ) ?? Reference();
		var layers = new List<LayerDefinition>();
		foreach ( var input in (node["Layers"] as JsonArray) ?? [] )
		{
			var layer = Connected( scope, input );
			switch ( (string)layer?["_class"] )
			{
				case "LocalLayerNode":
					layers.Add( new LayerDefinition
					{
						Input = Pose( scope, layer["Input"] ) ?? Reference(),
						Weight = Value( scope, layer["Weight"] ),
						BoneMask = Value( scope, layer["BoneMask"] ),
						Mode = Mode( (string)layer["BlendMode"] ),
						Synchronized = (bool?)layer["IsSynchronized"] ?? false,
						IgnoreEvents = (bool?)layer["IgnoreEvents"] ?? false,
					} );
					break;

				case "StateMachineLayerNode":
					if ( Pose( scope, layer["StateMachine"] ) is not StateMachineNode machine ) break;
					layers.Add( new LayerDefinition
					{
						Input = machine,
						Mode = Mode( (string)layer["BlendMode"] ),
						Synchronized = (bool?)layer["IsSynchronized"] ?? false,
						IgnoreEvents = (bool?)layer["IgnoreEvents"] ?? false,
						IsStateMachineLayer = true,
					} );
					break;
			}
		}

		return layers.Count == 0 ? basePose : new LayerBlendNode { Base = basePose, Layers = layers };
	}

	static LayerBlendMode Mode( string text ) => Enum.TryParse<LayerBlendMode>( text, true, out var m ) ? m : LayerBlendMode.Overlay;

	PoseNode Group( Scope scope, JsonObject node )
	{
		var inner = ScopeOf( node["Contents"] as JsonObject, scope, node );
		var output = Find( inner, "PoseResultNode" );
		return output is null ? Reference() : Pose( inner, output );
	}

	object GroupInput( Scope scope, JsonObject node )
	{
		if ( scope.Owner is null || scope.Outer is null ) return null;
		var source = Connected( scope.Outer, node["Source"] );
		if ( source is null ) return null;
		return (string)node["ValueType"] is "Pose" or null ? Pose( scope.Outer, source ) : Value( scope.Outer, source );
	}

	PoseNode IdSelector( Scope scope, JsonObject node )
	{
		var options = new List<(string, PoseNode)>();
		foreach ( var option in (node["Options"] as JsonArray)?.OfType<JsonObject>() ?? [] )
			if ( Pose( scope, option["Pose"] ) is { } pose ) options.Add( ((string)option["Id"] ?? "", pose) );

		var fallback = Pose( scope, node["Fallback"] );
		if ( options.Count == 0 ) return fallback ?? Reference();

		return new IdSelectorNode
		{
			Parameter = ParameterReference( (string)node["ParameterIdentifier"], (string)node["ParameterName"], GraphValueKind.Id ),
			Options = options,
			Fallback = fallback,
		};
	}

	PoseNode External( Scope scope, JsonObject node )
	{
		var slot = (string)node["SlotName"] ?? "";
		var fallback = Pose( scope, node["Fallback"] );
		if ( string.IsNullOrWhiteSpace( slot ) || definition.ExternalSlots.Contains( slot, StringComparer.OrdinalIgnoreCase ) ) return fallback ?? Reference();
		definition.ExternalSlots.Add( slot );
		return new ExternalGraphNode { Slot = slot, Fallback = fallback };
	}

	PoseNode StateMachine( Scope scope, JsonObject node )
	{
		var machine = new StateMachineNode { Index = nextIndex++ };
		emitted[(scope, (string)node["Identifier"] ?? "")] = machine;

		var states = (node["States"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
		if ( states.Count == 0 ) return Reference();

		var names = states.Select( s => (string)s["Name"] ?? "" ).ToList();
		foreach ( var s in states )
		{
			var events = (s["Events"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
			string[] Tags( string flag ) => events.Where( e => (bool?)e[flag] ?? false ).Select( e => (string)e["Id"] ).Where( x => !string.IsNullOrWhiteSpace( x ) ).ToArray();

			var state = new StateDefinition
			{
				Name = (string)s["Name"] ?? "",
				EntryTags = Tags( "IsEntry" ),
				FullyInTags = Tags( "IsFullyInState" ),
				ExitTags = Tags( "IsExit" ),
			};
			machine.States.Add( state );
		}

		// States' poses and layer data, then transitions (which may refer to any state)
		for ( var i = 0; i < states.Count; i++ )
		{
			var s = states[i];
			var state = machine.States[i];
			if ( !string.Equals( (string)s["Type"], "Off", StringComparison.OrdinalIgnoreCase ) )
			{
				var inner = ScopeOf( s["Graph"] as JsonObject, scope, null );
				var output = Find( inner, "PoseResultNode" );
				state.Pose = output is null ? Reference() : Pose( inner, output );
			}

			var layerScope = ScopeOf( s["LayerGraph"] as JsonObject, scope, null );
			if ( Find( layerScope, "StateLayerDataNode" ) is { } layer )
			{
				state.LayerWeight = Value( layerScope, layer["LayerWeight"] );
				state.LayerBoneMask = Value( layerScope, layer["BoneMask"] );
			}
		}

		var conduits = (node["Conduits"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
		var globalScope = ScopeOf( node["GlobalGraph"] as JsonObject, scope, null );
		var globals = globalScope.All.OfType<JsonObject>().Where( n => (string)n["_class"] == "GlobalTransitionNode" ).ToList();

		for ( var i = 0; i < states.Count; i++ )
		{
			var routes = new List<(JsonObject Transition, Scope Scope, string Target, bool Global)>();
			var explicitTargets = new HashSet<string>();
			foreach ( var conduit in conduits.Where( c => (string)c["From"] == names[i] ) )
			{
				var to = (string)conduit["To"] ?? "";
				explicitTargets.Add( to );
				var conduitScope = ScopeOf( conduit["Graph"] as JsonObject, scope, null );
				foreach ( var t in conduitScope.All.OfType<JsonObject>().Where( n => (string)n["_class"] == "TransitionNode" ) )
					routes.Add( (t, conduitScope, to, false) );
			}

			foreach ( var g in globals )
			{
				var to = (string)g["StateName"] ?? "";
				if ( to != names[i] && !explicitTargets.Contains( to ) ) routes.Add( (g, globalScope, to, true) );
			}

			routes.RemoveAll( r => Connected( r.Scope, r.Transition["Condition"] ) is null );

			var order = (states[i]["TransitionOrder"] as JsonArray)?.Select( x => (string)x ).ToList() ?? [];
			if ( order.Count > 0 )
				routes = routes.OrderBy( r => order.IndexOf( (string)r.Transition["Identifier"] ) is var k and >= 0 ? k : int.MaxValue ).ToList();

			foreach ( var route in routes )
			{
				var target = names.IndexOf( route.Target );
				if ( target < 0 ) continue;

				var duration = (float?)route.Transition["Duration"] ?? 0.2f;
				var durationOverride = Value( route.Scope, route.Transition["DurationOverride"] );
				var outer = transition;
				transition = new TransitionContext( machine, route.Global ? -1 : i, duration, durationOverride );
				var condition = Value( route.Scope, route.Transition["Condition"], cache: false ) ?? new ConstValue();
				transition = outer;

				machine.States[i].Transitions.Add( new TransitionDefinition
				{
					Target = target,
					Condition = condition,
					Duration = duration,
					DurationOverride = durationOverride,
					Easing = Enum.TryParse<Easing>( (string)route.Transition["BlendWeightEasing"], true, out var e ) ? e : Easing.Linear,
					CanBeForced = (bool?)route.Transition["CanBeForced"] ?? false,
					IsGlobal = route.Global,
				} );
			}
		}

		var entryScope = ScopeOf( node["EntryGraph"] as JsonObject, scope, null );
		if ( Find( entryScope, "EntryStateOverrideConditionsNode" ) is { } entry
			&& entry["States"] is JsonArray entryStates && entry["Conditions"] is JsonArray conditions )
		{
			for ( var k = 0; k < Math.Min( entryStates.Count, conditions.Count ); k++ )
			{
				var target = names.IndexOf( (string)entryStates[k] ?? "" );
				if ( target >= 0 && Value( entryScope, conditions[k] ) is { } condition ) machine.States[target].EntryCondition = condition;
			}
		}

		var defaultName = (string)node["DefaultState"] ?? "";
		machine.DefaultState = Math.Max( 0, names.IndexOf( defaultName ) );
		return machine;
	}

	ValueNode Value( Scope scope, JsonNode input, bool cache = true )
	{
		var node = Connected( scope, input );
		return node is null ? null : Value( scope, node, cache );
	}

	ValueNode Value( Scope scope, JsonObject node, bool cache = true )
	{
		var type = (string)node["_class"] ?? "";
		var key = (scope, (string)node["Identifier"] ?? "");
		var scoped = transition is not null && type == "StateCompletedConditionNode";
		if ( cache && !scoped && emitted.TryGetValue( key, out var done ) && done is ValueNode cached ) return cached;

		ValueNode value = type switch
		{
			_ when type.EndsWith( "ParameterNode", StringComparison.Ordinal ) && node["ParameterName"] is not null =>
				ParameterReference( (string)node["ParameterIdentifier"], (string)node["ParameterName"], ParameterKind( type ) ),
			"NotNode" => new NotValue( Value( scope, node["Value"] ) ),
			"AndNode" => new AndValue( Inputs( scope, node ) ),
			"OrNode" => new OrValue( Inputs( scope, node ) ),
			"BoneMaskNode" => Mask( node ),
			"StateCompletedConditionNode" => Completed( node ),
			"GroupInputNode" => GroupInput( scope, node ) as ValueNode,
			"ConstBoolNode" => new ConstValue( b: (bool?)node["Value"] ?? false ),
			"ConstFloatNode" => new ConstValue( f: (float?)node["Value"] ?? 0 ),
			_ => null,
		};

		if ( value is null )
		{
			Unsupported( type );
			value = new ConstValue();
		}

		if ( !scoped ) emitted[key] = value;
		return value;
	}

	ValueNode[] Inputs( Scope scope, JsonObject node ) =>
		(node["Inputs"] as JsonArray ?? []).Select( x => Value( scope, x ) ).Where( x => x is not null ).ToArray();

	static GraphValueKind ParameterKind( string type ) => type switch
	{
		"BoolParameterNode" => GraphValueKind.Bool,
		"FloatParameterNode" => GraphValueKind.Float,
		"IDParameterNode" => GraphValueKind.Id,
		"VectorParameterNode" => GraphValueKind.Vector,
		"TargetParameterNode" => GraphValueKind.Target,
		_ => GraphValueKind.Unknown,
	};

	// One the graph doesn't declare is added, undescribed, as the editor does
	ValueNode ParameterReference( string identifier, string name, GraphValueKind kind )
	{
		if ( identifier is not null && parameterById.TryGetValue( identifier, out var index ) && definition.Parameters[index].Kind == kind )
			return new ParameterRef( index );

		index = definition.ParameterIndex( name );
		if ( index >= 0 && definition.Parameters[index].Kind == kind ) return new ParameterRef( index );
		if ( string.IsNullOrWhiteSpace( name ) || kind == GraphValueKind.Unknown || index >= 0 ) return new ConstValue();

		definition.Parameters.Add( new GraphParameterInfo( name, kind ) );
		return new ParameterRef( definition.Parameters.Count - 1 );
	}

	static ValueNode Mask( JsonObject node )
	{
		var data = node["DefaultVariationData"] as JsonObject;
		var name = (string)data?["MaskOverride"];
		if ( string.IsNullOrWhiteSpace( name ) ) name = (string)node["BoneName"];
		return string.IsNullOrWhiteSpace( name )
			? new BoneMaskValue( null, (float?)node["DefaultWeight"] ?? 1 )
			: new BoneMaskValue( name, 1 );
	}

	ValueNode Completed( JsonObject node )
	{
		if ( transition is null || transition.SourceState < 0 ) return new ConstValue();
		var atClipEnd = (bool?)node["AtClipEnd"] ?? false;
		return new StateCompletedValue( transition.Machine, transition.SourceState, atClipEnd ? 0 : transition.Duration, atClipEnd ? null : transition.DurationOverride, false );
	}
}

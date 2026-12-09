using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Animation;

namespace Frtbox.Backend.Animation.Graph2;

internal sealed class GraphInstance
{
	readonly Dictionary<StateMachineNode, StateMachineState> machines = [];
	readonly Dictionary<BoneMaskValue, float[]> masks = [];
	readonly Stack<Transform[]> buffers = new();
	readonly PoseState root;

	public GraphInstance( GraphDefinition definition, AnimatedModelData model, ClipLibrary clips = null )
	{
		Definition = definition;
		Model = model;
		Clips = clips ?? ClipLibrary.Default;
		Parameters = new ParameterValues( definition );
		root = definition.Root?.CreateState( this ) ?? new ReferencePoseState( this );
	}

	public GraphDefinition Definition { get; }
	public AnimatedModelData Model { get; }
	public ClipLibrary Clips { get; }
	public ParameterValues Parameters { get; }

	public FrameOutput Output { get; } = new();

	public HashSet<string> Tags { get; } = new( StringComparer.OrdinalIgnoreCase );

	public Dictionary<string, GraphInstance> External { get; } = new( StringComparer.OrdinalIgnoreCase );

	bool started;

	public void Update( float dt, Span<Transform> local )
	{
		Tags.Clear();
		Output.Clear();
		root.EventWeight = 1;
		root.MotionWeight = 1;
		if ( !started )
		{
			started = true;
			root.Reset();
		}

		root.Update( dt );
		root.Sample( local );
		Parameters.ConsumeTriggers();
	}

	internal void Register( StateMachineNode node, StateMachineState state ) => machines[node] = state;
	internal StateMachineState StateMachine( StateMachineNode node ) => machines.GetValueOrDefault( node );

	internal Transform[] Rent() => buffers.Count > 0 ? buffers.Pop() : new Transform[Model.BoneCount];
	internal void Return( Transform[] buffer ) => buffers.Push( buffer );

	internal float[] BoneMask( BoneMaskValue mask )
	{
		if ( masks.TryGetValue( mask, out var weights ) ) return weights;

		weights = new float[Model.BoneCount];
		if ( string.IsNullOrEmpty( mask.MaskName ) ) Array.Fill( weights, Math.Clamp( mask.Weight, 0, 1 ) );
		else if ( Model.BoneMasks.TryGetValue( mask.MaskName, out var authored ) )
		{
			var set = new bool[weights.Length];
			for ( var i = 0; i < weights.Length; i++ )
			{
				if ( authored.TryGetValue( Model.Bones[i].Name, out var w ) ) { weights[i] = w; set[i] = true; }
				else if ( Model.Bones[i].Parent is var p and >= 0 ) { weights[i] = weights[p]; set[i] = set[p]; }
			}
		}
		else AnimationLog.Once( $"animation: {Definition.Name} uses bone mask '{mask.MaskName}', which the model's skeleton doesn't have" );

		masks[mask] = weights;
		return weights;
	}
}

internal sealed class ParameterValues
{
	readonly GraphDefinition definition;
	readonly bool[] bools;
	readonly float[] floats;
	readonly string[] ids;
	readonly Vector3[] vectors;
	readonly Transform[] targets;
	readonly bool[] targetSet;
	readonly bool[] triggers;

	public ParameterValues( GraphDefinition definition )
	{
		this.definition = definition;
		var n = definition.Parameters.Count;
		bools = new bool[n];
		floats = new float[n];
		ids = new string[n];
		vectors = new Vector3[n];
		targets = new Transform[n];
		targetSet = new bool[n];
		triggers = new bool[n];
		Reset();
	}

	public int Count => bools.Length;
	public GraphValueKind Kind( int i ) => Valid( i ) ? definition.Parameters[i].Kind : GraphValueKind.Unknown;
	public int IndexOf( string name ) => definition.ParameterIndex( name );

	bool Valid( int i ) => (uint)i < (uint)bools.Length;

	public void Reset()
	{
		for ( var i = 0; i < bools.Length; i++ ) Reset( i );
	}

	public void Reset( int i )
	{
		if ( !Valid( i ) ) return;
		var p = definition.Parameters[i];
		bools[i] = p.DefaultBool;
		floats[i] = p.DefaultFloat;
		ids[i] = p.DefaultId ?? "";
		vectors[i] = p.DefaultVector;
		targets[i] = Transform.Zero;
		targetSet[i] = false;
		triggers[i] = false;
	}

	public bool Bool( int i ) => Valid( i ) && (bools[i] || triggers[i]);
	public float Float( int i ) => Valid( i ) ? floats[i] : 0;
	public string Id( int i ) => Valid( i ) ? ids[i] : "";
	public Vector3 Vector( int i ) => Valid( i ) ? vectors[i] : Vector3.Zero;

	public bool TryTarget( int i, out Transform value )
	{
		value = Valid( i ) ? targets[i] : Transform.Zero;
		return Valid( i ) && targetSet[i];
	}

	public bool Set( int i, GraphValueKind kind, Action<int> write )
	{
		if ( Kind( i ) != kind ) return false;
		write( i );
		return true;
	}

	public bool SetBool( int i, bool v ) => Set( i, GraphValueKind.Bool, x => bools[x] = v );
	public bool SetFloat( int i, float v ) => Set( i, GraphValueKind.Float, x => floats[x] = v );
	public bool SetId( int i, string v ) => Set( i, GraphValueKind.Id, x => ids[x] = v ?? "" );
	public bool SetVector( int i, Vector3 v ) => Set( i, GraphValueKind.Vector, x => vectors[x] = v );
	public bool SetTarget( int i, Transform v, bool isSet ) => Set( i, GraphValueKind.Target, x => { targets[x] = v; targetSet[x] = isSet; } );
	public bool Trigger( int i ) => Set( i, GraphValueKind.Bool, x => triggers[x] = true );
	public bool TriggerPending( int i ) => Valid( i ) && triggers[i];

	public void ConsumeTriggers() => Array.Clear( triggers );
}

internal abstract class PoseState( GraphInstance g )
{
	protected GraphInstance Graph { get; } = g;

	// A clip fires its events only while it makes at least half of the final pose
	public float EventWeight { get; set; } = 1;

	public float MotionWeight { get; set; } = 1;

	protected void Weigh( PoseState child, float share, bool events = true, bool motion = true )
	{
		if ( child is null ) return;
		child.EventWeight = events ? EventWeight * share : 0;
		child.MotionWeight = motion ? MotionWeight * share : 0;
	}

	public virtual void Reset() { }

	public abstract void Update( float dt );
	public abstract void Sample( Span<Transform> local );

	public virtual float Duration => 0;

	public virtual float Time => 0;

	public virtual bool Finished => false;

	public virtual bool Synchronize( float normalizedTime ) => false;
}

internal sealed class ReferencePoseState( GraphInstance g ) : PoseState( g )
{
	public override void Update( float dt ) { }
	public override void Sample( Span<Transform> local ) => SequenceSampler.BindPose( Graph.Model, local );
}

internal sealed class ClipState : PoseState
{
	readonly ClipNode node;
	readonly AnimationSequence clip;
	float time;
	bool finished;

	public ClipState( GraphInstance g, ClipNode node ) : base( g )
	{
		this.node = node;
		clip = g.Clips.Resolve( node.Clip, g.Model );
	}

	public override float Duration => clip?.Duration / MathF.Max( MathF.Abs( node.Speed ), 1e-4f ) ?? 0;
	public override float Time => clip is null ? 0 : time / MathF.Max( MathF.Abs( node.Speed ), 1e-4f );
	public override bool Finished => finished;

	bool Reverse => node.PlayInReverse?.Bool( Graph ) ?? false;

	public override void Reset()
	{
		time = Reverse ? clip?.Duration ?? 0 : 0;
		finished = false;
	}

	public override bool Synchronize( float normalizedTime )
	{
		if ( clip is null ) return false;
		var target = Math.Clamp( normalizedTime, 0, 1 ) * clip.Duration;
		var step = target >= time ? target - time : target + clip.Duration - time;
		if ( node.Looping && EventWeight >= 0.5f ) Graph.Output.Crossed( clip, time, step, true );
		if ( MotionWeight > 0 && clip.Duration > 0 ) Graph.Output.RootMotion += clip.Movement * (step * MotionWeight);
		time = target;
		finished = !node.Looping && normalizedTime >= 1;
		return true;
	}

	public override void Update( float dt )
	{
		foreach ( var tag in node.Tags ) Graph.Tags.Add( tag );
		if ( clip is null ) return;
		if ( node.ResetTime?.Bool( Graph ) ?? false ) Reset();

		var duration = clip.Duration;
		var step = dt * node.Speed * (Reverse ? -1 : 1);
		if ( duration <= 0 )
		{
			finished = !node.Looping;
			return;
		}

		if ( EventWeight >= 0.5f ) Graph.Output.Crossed( clip, time, step, node.Looping );
		if ( MotionWeight > 0 && !(finished && !node.Looping) ) Graph.Output.RootMotion += clip.Movement * (dt * node.Speed * MotionWeight);

		time += step;
		if ( node.Looping ) time -= MathF.Floor( time / duration ) * duration;
		else
		{
			time = Math.Clamp( time, 0, duration );
			finished = step >= 0 ? time >= duration : time <= 0;
		}
	}

	public override void Sample( Span<Transform> local )
	{
		if ( clip is null ) SequenceSampler.BindPose( Graph.Model, local );
		else SequenceSampler.Sample( Graph.Model, clip, time, local );
	}
}

internal sealed class Blend1DState : PoseState
{
	readonly Blend1DNode node;
	readonly PoseState[] sources;
	int input0 = -1, input1 = -1;
	float weight, phase;

	public Blend1DState( GraphInstance g, Blend1DNode node ) : base( g )
	{
		this.node = node;
		sources = new PoseState[node.Sources.Count];
		for ( var i = 0; i < sources.Length; i++ ) sources[i] = node.Sources[i].CreateState( g );
	}

	public override float Duration => Blended( s => s.Duration );
	public override float Time => phase * Duration;
	public override bool Finished => !node.Looping && phase >= 1;

	float Blended( Func<PoseState, float> f ) => input0 < 0 ? 0 : f( sources[input0] ) + (f( sources[input1] ) - f( sources[input0] )) * weight;

	public override void Reset()
	{
		phase = 0;
		foreach ( var s in sources ) s.Reset();
	}

	public override bool Synchronize( float normalizedTime )
	{
		phase = normalizedTime;
		return true;
	}

	void Pick()
	{
		var value = node.Parameter?.Float( Graph ) ?? 0;
		var ranges = node.Ranges;
		if ( ranges.Count == 0 ) return;

		var r = ranges[0];
		if ( value <= r.Start ) { (input0, input1, weight) = (r.Input0, r.Input1, 0); return; }
		for ( var i = 0; i < ranges.Count; i++ )
		{
			r = ranges[i];
			if ( value <= r.End )
			{
				(input0, input1) = (r.Input0, r.Input1);
				weight = r.End > r.Start ? (value - r.Start) / (r.End - r.Start) : 1;
				return;
			}
		}

		(input0, input1, weight) = (r.Input0, r.Input1, 1);
	}

	public override void Update( float dt )
	{
		Pick();
		if ( input0 < 0 ) return;

		var duration = Duration;
		if ( duration > 0 )
		{
			phase += dt / duration;
			phase = node.Looping ? phase - MathF.Floor( phase ) : Math.Clamp( phase, 0, 1 );
		}

		Weigh( sources[input0], input0 == input1 ? 1 : 1 - weight );
		if ( input1 != input0 ) Weigh( sources[input1], weight );
		foreach ( var i in input0 == input1 ? new[] { input0 } : new[] { input0, input1 } )
			if ( !sources[i].Synchronize( phase ) ) sources[i].Update( dt );
			else sources[i].Update( 0 );
	}

	public override void Sample( Span<Transform> local )
	{
		if ( input0 < 0 )
		{
			SequenceSampler.BindPose( Graph.Model, local );
			return;
		}

		sources[input0].Sample( local );
		if ( weight <= 0 || input1 == input0 ) return;

		var other = Graph.Rent();
		sources[input1].Sample( other );
		SequenceSampler.Blend( local, other, weight );
		Graph.Return( other );
	}
}

internal sealed class LayerBlendState : PoseState
{
	readonly LayerBlendNode node;
	readonly PoseState basePose;
	readonly PoseState[] layers;
	readonly float[] weights;

	public LayerBlendState( GraphInstance g, LayerBlendNode node ) : base( g )
	{
		this.node = node;
		basePose = node.Base?.CreateState( g ) ?? new ReferencePoseState( g );
		layers = new PoseState[node.Layers.Count];
		weights = new float[layers.Length];
		for ( var i = 0; i < layers.Length; i++ ) layers[i] = node.Layers[i].Input?.CreateState( g ) ?? new ReferencePoseState( g );
	}

	public override float Duration => basePose.Duration;
	public override float Time => basePose.Time;
	public override bool Finished => basePose.Finished;
	public override bool Synchronize( float normalizedTime ) => basePose.Synchronize( normalizedTime );

	public override void Reset()
	{
		basePose.Reset();
		foreach ( var l in layers ) l.Reset();
	}

	public override void Update( float dt )
	{
		Weigh( basePose, 1 );
		basePose.Update( dt );
		for ( var i = 0; i < layers.Length; i++ )
		{
			var def = node.Layers[i];
			if ( def.IsStateMachineLayer )
			{
				Weigh( layers[i], weights[i], events: !def.IgnoreEvents, motion: false );
				layers[i].Update( dt );
				weights[i] = (layers[i] as StateMachineState)?.LayerWeight ?? 1;
				continue;
			}

			weights[i] = Math.Clamp( def.Weight?.Float( Graph ) ?? 1, 0, 1 );
			if ( weights[i] <= 0 ) continue;
			Weigh( layers[i], weights[i], events: !def.IgnoreEvents, motion: false );

			if ( def.Synchronized && basePose.Duration > 0 && layers[i].Synchronize( basePose.Time / basePose.Duration ) ) layers[i].Update( 0 );
			else layers[i].Update( dt );
		}
	}

	public override void Sample( Span<Transform> local )
	{
		basePose.Sample( local );
		var layer = Graph.Rent();
		for ( var i = 0; i < layers.Length; i++ )
		{
			if ( weights[i] <= 0 ) continue;
			var def = node.Layers[i];
			var mask = def.IsStateMachineLayer ? (layers[i] as StateMachineState)?.LayerMask : def.BoneMask?.Mask( Graph );

			layers[i].Sample( layer );
			Blend( local, layer, weights[i], mask, def.Mode );
		}

		Graph.Return( layer );
	}

	// The model-space modes blend like overlay here
	static void Blend( Span<Transform> into, ReadOnlySpan<Transform> layer, float weight, float[] mask, LayerBlendMode mode )
	{
		for ( var b = 0; b < into.Length; b++ )
		{
			var w = weight * (mask is null ? 1 : mask[b]);
			if ( w <= 0 ) continue;

			if ( mode is LayerBlendMode.Additive or LayerBlendMode.ModelSpaceAdditive )
			{
				var delta = Transform.Lerp( Transform.Zero, layer[b], w, false );
				into[b] = new Transform( into[b].Position + delta.Position, into[b].Rotation * delta.Rotation, into[b].Scale * delta.Scale );
			}
			else into[b] = w >= 1 ? layer[b] : Transform.Lerp( into[b], layer[b], w, false );
		}
	}
}

internal sealed class StateMachineState : PoseState
{
	readonly StateMachineNode node;
	readonly PoseState[] states;
	int current = -1, source = -1;
	TransitionDefinition transition;
	float transitionTime, transitionDuration, timeInState;
	Transform[] frozenSource;

	public StateMachineState( GraphInstance g, StateMachineNode node ) : base( g )
	{
		this.node = node;
		states = new PoseState[node.States.Count];
		for ( var i = 0; i < states.Length; i++ ) states[i] = node.States[i].Pose?.CreateState( g );
		g.Register( node, this );
	}

	public int Current => current;
	public bool Transitioning => transition is not null;
	public float TransitionProgress => transition is null ? 1 : Ease( transition.Easing, transitionDuration > 0 ? Math.Clamp( transitionTime / transitionDuration, 0, 1 ) : 1 );

	PoseState Active => current >= 0 ? states[current] : null;

	public override float Duration => Active?.Duration ?? 0;
	public override float Time => Active?.Time ?? 0;
	public override bool Finished => Active?.Finished ?? false;

	public float LayerWeight
	{
		get
		{
			var target = StateWeight( current );
			return transition is null || source < 0 ? target : StateWeight( source ) + (target - StateWeight( source )) * TransitionProgress;
		}
	}

	float StateWeight( int i ) => i < 0 ? 0 : node.States[i].Pose is null ? 0 : Math.Clamp( node.States[i].LayerWeight?.Float( Graph ) ?? 1, 0, 1 );

	public float[] LayerMask
	{
		get
		{
			var target = current < 0 ? null : node.States[current].LayerBoneMask?.Mask( Graph );
			if ( transition is null || source < 0 ) return target;
			var from = node.States[source].LayerBoneMask?.Mask( Graph );
			if ( from is null && target is null ) return null;

			var t = TransitionProgress;
			var blended = new float[Graph.Model.BoneCount];
			for ( var b = 0; b < blended.Length; b++ )
			{
				var a = from?[b] ?? 1;
				blended[b] = a + ((target?[b] ?? 1) - a) * t;
			}

			return blended;
		}
	}

	public override void Reset()
	{
		transition = null;
		source = -1;
		current = -1;
	}

	void Enter( int state )
	{
		current = state;
		timeInState = 0;
		states[state]?.Reset();
	}

	public override void Update( float dt )
	{
		if ( current < 0 )
		{
			var entry = node.DefaultState;
			for ( var i = 0; i < node.States.Count; i++ )
				if ( node.States[i].EntryCondition?.Bool( Graph ) ?? false ) { entry = i; break; }
			Enter( Math.Clamp( entry, 0, states.Length - 1 ) );
		}

		// Conditions see the state as it was after last update, then the poses move on
		if ( transition is null || transition.CanBeForced )
		{
			foreach ( var t in node.States[current].Transitions )
			{
				if ( t.Target == current || ReferenceEquals( t, transition ) ) continue;
				if ( !(t.Condition?.Bool( Graph ) ?? false) ) continue;
				Start( t );
				break;
			}
		}

		timeInState += dt;
		var progress = TransitionProgress;
		Weigh( Active, progress );
		Active?.Update( dt );

		if ( transition is not null )
		{
			transitionTime += dt;
			if ( frozenSource is null && source >= 0 && states[source] is { } from )
			{
				Weigh( from, 1 - progress );
				from.Update( dt );
			}
			if ( transitionTime >= transitionDuration ) Finish();
		}

		var s = node.States[current];
		foreach ( var tag in transition is null ? s.FullyInTags : s.EntryTags ) Graph.Tags.Add( tag );
		if ( transition is not null && source >= 0 ) foreach ( var tag in node.States[source].ExitTags ) Graph.Tags.Add( tag );
	}

	void Start( TransitionDefinition t )
	{
		if ( transition is not null )
		{
			frozenSource ??= new Transform[Graph.Model.BoneCount];
			Sample( frozenSource );
		}
		else frozenSource = null;

		source = current;
		transition = t;
		transitionTime = 0;
		transitionDuration = Math.Max( 0, t.DurationOverride?.Float( Graph ) ?? t.Duration );
		Enter( t.Target );
		if ( transitionDuration <= 0 ) Finish();
	}

	void Finish()
	{
		transition = null;
		source = -1;
		frozenSource = null;
	}

	public override void Sample( Span<Transform> local )
	{
		if ( Active is null ) SequenceSampler.BindPose( Graph.Model, local );
		else Active.Sample( local );

		if ( transition is null ) return;

		var from = Graph.Rent();
		if ( frozenSource is not null ) frozenSource.AsSpan().CopyTo( from );
		else if ( source >= 0 && states[source] is { } s ) s.Sample( from );
		else SequenceSampler.BindPose( Graph.Model, from );

		SequenceSampler.Blend( from, local, TransitionProgress );
		from.AsSpan().CopyTo( local );
		Graph.Return( from );
	}

	public bool IsStateCompleted( StateCompletedValue condition, GraphInstance g )
	{
		if ( current != condition.State ) return false;
		if ( condition.RequireFullyInState && transition is not null ) return false;

		var pose = states[current];
		if ( pose is null ) return true;
		if ( pose.Finished ) return true;

		var duration = pose.Duration;
		if ( duration <= 0 ) return timeInState > 0;

		var window = Math.Max( 0, condition.DurationOverride?.Float( g ) ?? condition.Duration );
		return duration - pose.Time <= window + 1e-4f || timeInState >= duration;
	}

	internal static float Ease( Easing easing, float t )
	{
		static float In( float t, int p ) => MathF.Pow( t, p );
		static float Out( float t, int p ) => 1 - MathF.Pow( 1 - t, p );
		static float InOut( float t, int p ) => t < 0.5f ? MathF.Pow( 2, p - 1 ) * MathF.Pow( t, p ) : 1 - MathF.Pow( -2 * t + 2, p ) / 2;

		return easing switch
		{
			Easing.InQuad => In( t, 2 ),
			Easing.OutQuad => Out( t, 2 ),
			Easing.InOutQuad => InOut( t, 2 ),
			Easing.InCubic => In( t, 3 ),
			Easing.OutCubic => Out( t, 3 ),
			Easing.InOutCubic => InOut( t, 3 ),
			Easing.InQuart => In( t, 4 ),
			Easing.OutQuart => Out( t, 4 ),
			Easing.InOutQuart => InOut( t, 4 ),
			Easing.InQuint => In( t, 5 ),
			Easing.OutQuint => Out( t, 5 ),
			Easing.InOutQuint => InOut( t, 5 ),
			_ => t,
		};
	}
}

internal sealed class IdSelectorState : PoseState
{
	readonly IdSelectorNode node;
	readonly PoseState[] options;
	readonly PoseState fallback;
	int selected = -2;

	public IdSelectorState( GraphInstance g, IdSelectorNode node ) : base( g )
	{
		this.node = node;
		options = new PoseState[node.Options.Count];
		for ( var i = 0; i < options.Length; i++ ) options[i] = node.Options[i].Pose?.CreateState( g );
		fallback = node.Fallback?.CreateState( g );
	}

	public int Selected => selected;

	PoseState Active => selected >= 0 ? options[selected] : fallback;

	public override float Duration => Active?.Duration ?? 0;
	public override float Time => Active?.Time ?? 0;
	public override bool Finished => Active?.Finished ?? false;

	public override void Reset()
	{
		selected = -2;
	}

	public override void Update( float dt )
	{
		var id = node.Parameter?.Id( Graph ) ?? "";
		var pick = -1;
		for ( var i = 0; i < options.Length; i++ )
			if ( string.Equals( node.Options[i].Id, id, StringComparison.OrdinalIgnoreCase ) ) { pick = i; break; }

		if ( pick != selected )
		{
			selected = pick;
			Active?.Reset();
		}

		Weigh( Active, 1 );
		Active?.Update( dt );
	}

	public override void Sample( Span<Transform> local )
	{
		if ( Active is null ) SequenceSampler.BindPose( Graph.Model, local );
		else Active.Sample( local );
	}
}

internal sealed class ExternalGraphState : PoseState
{
	readonly ExternalGraphNode node;
	readonly PoseState fallback;
	GraphInstance connected;

	public ExternalGraphState( GraphInstance g, ExternalGraphNode node ) : base( g )
	{
		this.node = node;
		fallback = node.Fallback?.CreateState( g );
	}

	public override float Duration => connected is null ? fallback?.Duration ?? 0 : 0;
	public override float Time => connected is null ? fallback?.Time ?? 0 : 0;

	public override void Reset() => fallback?.Reset();

	Transform[] pose;

	public override void Update( float dt )
	{
		connected = Graph.External.GetValueOrDefault( node.Slot );
		if ( connected is null )
		{
			Weigh( fallback, 1 );
			fallback?.Update( dt );
			return;
		}

		pose ??= new Transform[Graph.Model.BoneCount];
		connected.Update( dt, pose );
		foreach ( var tag in connected.Tags ) Graph.Tags.Add( tag );
		if ( EventWeight >= 0.5f ) Graph.Output.Events.AddRange( connected.Output.Events );
		Graph.Output.RootMotion += connected.Output.RootMotion * MotionWeight;
	}

	public override void Sample( Span<Transform> local )
	{
		if ( connected is not null ) pose.AsSpan().CopyTo( local );
		else if ( fallback is not null ) fallback.Sample( local );
		else SequenceSampler.BindPose( Graph.Model, local );
	}
}

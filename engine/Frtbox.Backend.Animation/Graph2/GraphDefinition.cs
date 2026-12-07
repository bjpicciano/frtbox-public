using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Animation;

namespace Frtbox.Backend.Animation.Graph2;

internal sealed class GraphDefinition
{
	public string Name { get; init; } = "";
	public string ModelName { get; init; } = "";
	public string SkeletonName { get; init; } = "";
	public List<GraphParameterInfo> Parameters { get; } = [];
	public PoseNode Root { get; set; }

	public List<string> Clips { get; } = [];

	public List<string> ExternalSlots { get; } = [];

	public SortedSet<string> Unsupported { get; } = new( StringComparer.Ordinal );

	public int ParameterIndex( string name )
	{
		for ( var i = 0; i < Parameters.Count; i++ )
			if ( string.Equals( Parameters[i].Name, name, StringComparison.OrdinalIgnoreCase ) ) return i;
		return -1;
	}
}

internal sealed record GraphParameterInfo( string Name, GraphValueKind Kind )
{
	public bool DefaultBool { get; init; }
	public float DefaultFloat { get; init; }
	public string DefaultId { get; init; } = "";
	public Vector3 DefaultVector { get; init; }
	public float Min { get; init; }
	public float Max { get; init; }
	public IReadOnlyList<string> Options { get; init; } = [];
}

internal abstract class ValueNode
{
	public virtual bool Bool( GraphInstance g ) => false;
	public virtual float Float( GraphInstance g ) => 0;
	public virtual string Id( GraphInstance g ) => "";
	public virtual Vector3 Vector( GraphInstance g ) => Vector3.Zero;

	public virtual float[] Mask( GraphInstance g ) => null;
}

internal sealed class ParameterRef( int index ) : ValueNode
{
	public int Index { get; } = index;
	public override bool Bool( GraphInstance g ) => g.Parameters.Bool( Index );
	public override float Float( GraphInstance g ) => g.Parameters.Float( Index );
	public override string Id( GraphInstance g ) => g.Parameters.Id( Index );
	public override Vector3 Vector( GraphInstance g ) => g.Parameters.Vector( Index );
}

internal sealed class ConstValue( bool b = false, float f = 0, string id = "" ) : ValueNode
{
	public override bool Bool( GraphInstance g ) => b;
	public override float Float( GraphInstance g ) => f;
	public override string Id( GraphInstance g ) => id;
}

internal sealed class NotValue( ValueNode value ) : ValueNode
{
	public override bool Bool( GraphInstance g ) => !(value?.Bool( g ) ?? false);
}

internal sealed class AndValue( ValueNode[] values ) : ValueNode
{
	public override bool Bool( GraphInstance g )
	{
		foreach ( var v in values ) if ( !v.Bool( g ) ) return false;
		return values.Length > 0;
	}
}

internal sealed class OrValue( ValueNode[] values ) : ValueNode
{
	public override bool Bool( GraphInstance g )
	{
		foreach ( var v in values ) if ( v.Bool( g ) ) return true;
		return false;
	}
}

internal sealed class BoneMaskValue( string name, float weight ) : ValueNode
{
	public string MaskName { get; } = name;
	public float Weight { get; } = weight;
	public override float[] Mask( GraphInstance g ) => g.BoneMask( this );
}

internal sealed class StateCompletedValue( StateMachineNode machine, int state, float duration, ValueNode durationOverride, bool requireFullyInState ) : ValueNode
{
	public StateMachineNode Machine { get; } = machine;
	public int State { get; } = state;
	public float Duration { get; } = duration;
	public ValueNode DurationOverride { get; } = durationOverride;
	public bool RequireFullyInState { get; } = requireFullyInState;

	public override bool Bool( GraphInstance g ) => g.StateMachine( Machine )?.IsStateCompleted( this, g ) ?? false;
}

internal abstract class PoseNode
{
	public int Index { get; set; } = -1;

	public abstract PoseState CreateState( GraphInstance g );
}

internal sealed class ReferencePoseNode : PoseNode
{
	public override PoseState CreateState( GraphInstance g ) => new ReferencePoseState( g );
}

internal sealed class ClipNode : PoseNode
{
	public string Clip { get; init; } = "";
	public bool Looping { get; init; } = true;
	public float Speed { get; init; } = 1;
	public ValueNode PlayInReverse { get; init; }
	public ValueNode ResetTime { get; init; }

	public IReadOnlyList<string> Tags { get; init; } = [];

	public override PoseState CreateState( GraphInstance g ) => new ClipState( g, this );
}

internal sealed class Blend1DNode : PoseNode
{
	public ValueNode Parameter { get; init; }
	public IReadOnlyList<PoseNode> Sources { get; init; } = [];
	public IReadOnlyList<(int Input0, int Input1, float Start, float End)> Ranges { get; init; } = [];
	public bool Looping { get; init; } = true;

	public override PoseState CreateState( GraphInstance g ) => new Blend1DState( g, this );
}

internal enum LayerBlendMode { Overlay, Additive, ModelSpace, ModelSpaceRotationOnly, ModelSpaceAdditive, ModelSpaceHierarchical }

internal sealed class LayerDefinition
{
	public PoseNode Input { get; init; }
	public ValueNode Weight { get; init; }
	public ValueNode BoneMask { get; init; }
	public LayerBlendMode Mode { get; init; }
	public bool Synchronized { get; init; }
	public bool IgnoreEvents { get; init; }

	public bool IsStateMachineLayer { get; init; }
}

internal sealed class LayerBlendNode : PoseNode
{
	public PoseNode Base { get; init; }
	public IReadOnlyList<LayerDefinition> Layers { get; init; } = [];

	public override PoseState CreateState( GraphInstance g ) => new LayerBlendState( g, this );
}

internal enum Easing { Linear, InQuad, OutQuad, InOutQuad, InCubic, OutCubic, InOutCubic, InQuart, OutQuart, InOutQuart, InQuint, OutQuint, InOutQuint }

internal sealed class TransitionDefinition
{
	public int Target { get; init; }
	public ValueNode Condition { get; init; }
	public float Duration { get; init; } = 0.2f;
	public ValueNode DurationOverride { get; init; }
	public Easing Easing { get; init; }
	public bool CanBeForced { get; init; }
	public bool IsGlobal { get; init; }
}

internal sealed class StateDefinition
{
	public string Name { get; init; } = "";

	public PoseNode Pose { get; set; }

	public List<TransitionDefinition> Transitions { get; } = [];
	public ValueNode EntryCondition { get; set; }
	public ValueNode LayerWeight { get; set; }
	public ValueNode LayerBoneMask { get; set; }
	public IReadOnlyList<string> EntryTags { get; init; } = [];
	public IReadOnlyList<string> FullyInTags { get; init; } = [];
	public IReadOnlyList<string> ExitTags { get; init; } = [];
}

internal sealed class StateMachineNode : PoseNode
{
	public List<StateDefinition> States { get; } = [];
	public int DefaultState { get; set; }

	public override PoseState CreateState( GraphInstance g ) => new StateMachineState( g, this );
}

internal sealed class IdSelectorNode : PoseNode
{
	public ValueNode Parameter { get; init; }
	public IReadOnlyList<(string Id, PoseNode Pose)> Options { get; init; } = [];
	public PoseNode Fallback { get; init; }

	public override PoseState CreateState( GraphInstance g ) => new IdSelectorState( g, this );
}

internal sealed class ExternalGraphNode : PoseNode
{
	public string Slot { get; init; } = "";
	public PoseNode Fallback { get; init; }

	public override PoseState CreateState( GraphInstance g ) => new ExternalGraphState( g, this );
}

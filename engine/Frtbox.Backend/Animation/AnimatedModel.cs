using System;
using System.Collections.Generic;

namespace Frtbox.Backend.Animation;

// Lives here, below both the model loader and the animation module, so neither references the other
internal interface IAnimatedModel
{
	// Read once per animation instance and model, so it must not change after the model loads
	AnimatedModelData AnimationData { get; }
}

internal static class AttachedAnimation
{
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, AnimatedModelData> attached = new();

	public static void Attach( object source, AnimatedModelData data ) => attached.AddOrUpdate( source, data );

	public static AnimatedModelData Of( object source ) => source is not null && attached.TryGetValue( source, out var data ) ? data : null;
}

internal sealed class AnimatedModelData
{
	readonly Dictionary<string, int> boneIndex = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<uint, int> boneToken = [];
	readonly Dictionary<string, AnimationSequence> sequenceByName = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, ModelAttachmentPoint> attachmentByName = new( StringComparer.OrdinalIgnoreCase );

	public AnimatedModelData( IReadOnlyList<SkeletonBone> bones, IReadOnlyList<AnimationSequence> sequences = null, IReadOnlyList<ModelAttachmentPoint> attachments = null, IReadOnlyList<RenderBoneBox> boneBoxes = null )
	{
		Bones = bones ?? [];
		Sequences = sequences ?? [];
		Attachments = attachments ?? [];
		BoneBoxes = boneBoxes ?? [];

		BindModel = new Transform[Bones.Count];
		for ( var i = 0; i < Bones.Count; i++ )
		{
			var parent = Bones[i].Parent;
			if ( parent >= i ) throw new ArgumentException( $"bone {i} ({Bones[i].Name}) comes before its parent {parent}" );
			BindModel[i] = parent < 0 ? Bones[i].Local : BindModel[parent].ToWorld( Bones[i].Local );
			boneIndex.TryAdd( Bones[i].Name ?? "", i );
			if ( !string.IsNullOrEmpty( Bones[i].Name ) ) boneToken.TryAdd( new Sandbox.StringToken( Bones[i].Name ).Value, i );
		}

		foreach ( var s in Sequences ) sequenceByName.TryAdd( s.Name ?? "", s );
		foreach ( var a in Attachments ) attachmentByName.TryAdd( a.Name ?? "", a );
	}

	public IReadOnlyList<SkeletonBone> Bones { get; }

	public Transform[] BindModel { get; }

	public IReadOnlyList<AnimationSequence> Sequences { get; }
	public IReadOnlyList<ModelAttachmentPoint> Attachments { get; }

	public IReadOnlyList<RenderBoneBox> BoneBoxes { get; }

	public int BoneCount => Bones.Count;

	public IReadOnlyDictionary<string, IReadOnlyDictionary<string, float>> BoneMasks { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, float>>( StringComparer.OrdinalIgnoreCase );

	public IReadOnlyList<string> FlexControllers { get; init; } = [];

	public string AnimGraph2 { get; init; }

	public string AnimGraph { get; init; }

	public int FindBone( string name ) => name is not null && boneIndex.TryGetValue( name, out var i ) ? i : -1;

	public int FindBone( Sandbox.StringToken name ) => name.Value != 0 && boneToken.TryGetValue( name.Value, out var i ) ? i : -1;

	// The bone's own box, as a render mesh's skeleton keeps it
	public bool TryGetBoneBox( string name, out Vector3 center, out Vector3 size )
	{
		center = default;
		size = default;
		var bone = FindBone( name );
		if ( bone < 0 ) return false;

		foreach ( var box in BoneBoxes )
		{
			if ( box.Bone != bone ) continue;
			center = (box.Mins + box.Maxs) * 0.5f;
			size = box.Maxs - box.Mins;
			return true;
		}

		return false;
	}

	public AnimationSequence FindSequence( string name ) => name is not null && sequenceByName.TryGetValue( name, out var s ) ? s : null;

	public ModelAttachmentPoint FindAttachment( string name ) => name is not null && attachmentByName.TryGetValue( name, out var a ) ? a : null;

	public AnimatedModelData WithFlexControllers( IReadOnlyList<string> flexControllers ) => new( Bones, Sequences, Attachments, BoneBoxes )
	{
		BoneMasks = BoneMasks,
		FlexControllers = flexControllers ?? [],
		AnimGraph2 = AnimGraph2,
		AnimGraph = AnimGraph,
	};

	public static AnimatedModelData FromModelSpace( IReadOnlyList<(string Name, int Parent, Transform Model)> bones, IReadOnlyList<AnimationSequence> sequences = null, IReadOnlyList<ModelAttachmentPoint> attachments = null, IReadOnlyList<RenderBoneBox> boneBoxes = null )
	{
		var list = new SkeletonBone[bones.Count];
		for ( var i = 0; i < bones.Count; i++ )
		{
			var (name, parent, model) = bones[i];
			list[i] = new SkeletonBone( name, parent, parent < 0 ? model : bones[parent].Model.ToLocal( model ) );
		}

		return new AnimatedModelData( list, sequences, attachments, boneBoxes );
	}
}

internal readonly record struct SkeletonBone( string Name, int Parent, Transform Local );

internal sealed record ModelAttachmentPoint( string Name, int Bone, Transform Local, bool IgnoreRotation = false );

internal readonly record struct RenderBoneBox( int Bone, Vector3 Mins, Vector3 Maxs );

internal sealed class AnimationSequence
{
	public string Name { get; init; }
	public float FrameRate { get; init; } = 30;
	public int FrameCount { get; init; } = 1;
	public bool Looping { get; init; } = true;

	public bool Delta { get; init; }

	public float FadeInTime { get; init; }

	public IReadOnlyList<BoneTrack> Tracks { get; init; } = [];

	public IReadOnlyList<ClipEvent> Events { get; init; } = [];

	public Vector3 Movement { get; init; }

	public float Duration => FrameCount > 1 && FrameRate > 0 ? (FrameCount - 1) / FrameRate : 0;
}

internal sealed class BoneTrack
{
	public string Bone { get; init; }
	public Vector3[] Positions { get; init; } = [];
	public Rotation[] Rotations { get; init; } = [];
	public Vector3[] Scales { get; init; } = [];
}

internal sealed record ClipEvent( float Time, string Name, IReadOnlyDictionary<string, object> Data );

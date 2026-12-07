using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Animation.Procedural;

internal sealed class AnimSkeletonResource : NativeResource, IHAnimSkeleton
{
	public readonly record struct Bone( string Name, int Parent, Transform Local );

	public string Name { get; }
	public IReadOnlyList<Bone> Bones { get; }
	public IReadOnlyList<(string Name, IReadOnlyList<string> Channels)> ChannelSets { get; }
	public IReadOnlyList<string> Masks { get; }
	public int LowLodBoneCount { get; }
	public bool IsProp { get; }

	readonly Transform[] modelSpace;

	public AnimSkeletonResource( string name, IReadOnlyList<Bone> bones, IReadOnlyList<(string, IReadOnlyList<string>)> channelSets, IReadOnlyList<string> masks, int lowLodBoneCount, bool isProp )
	{
		Name = name;
		Bones = bones;
		ChannelSets = channelSets;
		Masks = masks;
		LowLodBoneCount = lowLodBoneCount;
		IsProp = isProp;

		modelSpace = new Transform[bones.Count];
		for ( var i = 0; i < bones.Count; i++ )
		{
			var parent = bones[i].Parent;
			modelSpace[i] = parent >= 0 && parent < i ? modelSpace[parent].ToWorld( bones[i].Local ) : bones[i].Local;
		}
	}

	bool Has( int i ) => (uint)i < (uint)Bones.Count;

	public bool HasChannel( string set, string channel ) => ChannelSets.Any( s => string.Equals( s.Name, set, StringComparison.OrdinalIgnoreCase )
		&& s.Channels.Any( c => string.Equals( c, channel, StringComparison.OrdinalIgnoreCase ) ) );

	int IHAnimSkeleton.GetNumBones() => Bones.Count;
	bool IHAnimSkeleton.HasFloatChannel( string set, string channel ) => HasChannel( set, channel );
	int IHAnimSkeleton.GetLowLODBoneCount() => LowLodBoneCount;
	string IHAnimSkeleton.GetBoneName( int idx ) => Has( idx ) ? Bones[idx].Name : "";
	int IHAnimSkeleton.GetParentBoneIndex( int idx ) => Has( idx ) ? Bones[idx].Parent : -1;
	Transform IHAnimSkeleton.GetBoneParentSpaceTransformS2( int idx ) => Has( idx ) ? Bones[idx].Local : Transform.Zero;
	Transform IHAnimSkeleton.GetBoneModelSpaceTransformS2( int idx ) => Has( idx ) ? modelSpace[idx] : Transform.Zero;
	bool IHAnimSkeleton.IsPropSkeleton() => IsProp;
	bool IHAnimSkeleton.HasSyntheticRootBone() => false;
	int IHAnimSkeleton.GetNumSecondarySkeletons() => 0;
	string IHAnimSkeleton.GetSecondarySkeletonName( int idx ) => "";
	int IHAnimSkeleton.GetNumMaskDefinitions() => Masks.Count;
	string IHAnimSkeleton.GetMaskDefinitionName( int idx ) => (uint)idx < (uint)Masks.Count ? Masks[idx] : "";
}

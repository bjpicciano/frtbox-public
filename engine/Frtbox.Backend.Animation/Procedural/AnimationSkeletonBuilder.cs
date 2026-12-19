using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Animation.Procedural;

internal sealed class AnimationSkeletonBuilder : NativeObject, IAnimationSkeletonBuilder
{
	readonly List<AnimSkeletonResource.Bone> bones = [];
	readonly List<(string Name, List<string> Channels)> channelSets = [];
	readonly List<string> masks = [];

	void IAnimationSkeletonBuilder.DeleteThis() => Free();

	void IAnimationSkeletonBuilder.AddBone( string name, int parent, Transform transform ) =>
		bones.Add( new AnimSkeletonResource.Bone( name ?? "", parent >= 0 && parent < bones.Count ? parent : -1, transform ) );

	int IAnimationSkeletonBuilder.AddFloatChannelSet( string name )
	{
		if ( string.IsNullOrEmpty( name ) || channelSets.Any( s => string.Equals( s.Name, name, StringComparison.OrdinalIgnoreCase ) ) ) return -1;
		channelSets.Add( (name, []) );
		return channelSets.Count - 1;
	}

	bool IAnimationSkeletonBuilder.AddFloatChannel( int set, string name )
	{
		if ( (uint)set >= (uint)channelSets.Count || string.IsNullOrEmpty( name ) ) return false;
		channelSets[set].Channels.Add( name );
		return true;
	}

	// The weights only matter to blending, which no clip made in code reaches; the name is kept
	bool IAnimationSkeletonBuilder.AddBoneMask( string name, IntPtr weights, int count, float defaultFloatChannelWeight )
	{
		if ( string.IsNullOrEmpty( name ) || weights == IntPtr.Zero || count != bones.Count + channelSets.Sum( s => s.Channels.Count ) ) return false;
		masks.Add( name );
		return true;
	}

	// A compiled skeleton's data (compiled) isn't read: only bones added make a skeleton
	IHAnimSkeleton IAnimationSkeletonBuilder.CreateResource( string name, int lowLODBoneCount, bool isProp, IKeyValues3 compiled )
	{
		if ( bones.Count == 0 ) return null;
		return new AnimSkeletonResource( name ?? "", bones.ToArray(), channelSets.Select( s => (s.Name, (IReadOnlyList<string>)s.Channels.ToArray()) ).ToArray(),
			masks.ToArray(), Math.Clamp( lowLODBoneCount, 0, bones.Count ), isProp );
	}

	sealed class Factory : IAnimationSkeletonBuilderStatic
	{
		IAnimationSkeletonBuilder IAnimationSkeletonBuilderStatic.Create() => new AnimationSkeletonBuilder();
	}
}

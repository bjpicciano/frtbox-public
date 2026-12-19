using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Animation.Procedural;

internal sealed unsafe class AnimationClipBuilder( IHAnimSkeleton skeleton ) : NativeObject, IAnimationClipBuilder
{
	readonly List<Transform[]> frames = [];
	readonly List<Transform> rootMotion = [];
	readonly List<AnimClipResource.FloatTrack> floatTracks = [];
	readonly List<AnimClipResource.SyncEvent> syncEvents = [];
	readonly List<AnimClipResource.ManagedEvent> events = [];

	void IAnimationClipBuilder.DeleteThis() => Free();

	// A frame is one parent-space transform per skeleton bone, laid out as managed's Transform
	bool IAnimationClipBuilder.AddFrame( IntPtr transforms, int count, Transform motion )
	{
		if ( skeleton is null || transforms == IntPtr.Zero || count != skeleton.GetNumBones() ) return false;
		frames.Add( new ReadOnlySpan<Transform>( (void*)transforms, count ).ToArray() );
		rootMotion.Add( motion );
		return true;
	}

	bool IAnimationClipBuilder.AddFloatChannelTrack( string set, string channel, IntPtr values, int count )
	{
		if ( skeleton is null || values == IntPtr.Zero || count <= 0 || !skeleton.HasFloatChannel( set, channel ) ) return false;
		floatTracks.Add( new AnimClipResource.FloatTrack( set, channel, new ReadOnlySpan<float>( (void*)values, count ).ToArray() ) );
		return true;
	}

	void IAnimationClipBuilder.AddSyncEvent( float time, string name ) => syncEvents.Add( new AnimClipResource.SyncEvent( time, name ?? "" ) );

	void IAnimationClipBuilder.AddManagedEvent( float time, float duration, string type, string json ) =>
		events.Add( new AnimClipResource.ManagedEvent( time, duration, type ?? "", json ?? "" ) );

	// A compressed clip (compressed) is a compiled one's data, which isn't read: only frames added make a clip
	IHAnimClip IAnimationClipBuilder.CreateResource( string name, string skeletonName, float frameRate, bool additive, bool disableInterpolation, IKeyValues3 compressed )
	{
		if ( skeleton is null || frames.Count == 0 || !float.IsFinite( frameRate ) || frameRate <= 0 ) return null;
		return new AnimClipResource( name ?? "", skeletonName ?? "", skeleton, frameRate, additive, disableInterpolation,
			frames.ToArray(), rootMotion.ToArray(), floatTracks.ToArray(), syncEvents.ToArray(), events.OrderBy( e => e.Time ).ToArray() );
	}

	sealed class Factory : IAnimationClipBuilderStatic
	{
		IAnimationClipBuilder IAnimationClipBuilderStatic.Create( IHAnimSkeleton skeleton ) => new AnimationClipBuilder( skeleton );
	}
}

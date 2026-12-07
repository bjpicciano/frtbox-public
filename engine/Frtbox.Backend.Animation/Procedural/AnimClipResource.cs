using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Resources;
using Sandbox;

namespace Frtbox.Backend.Animation.Procedural;

// Managed events are authored as native's generic AE_MANAGED_EVENT with a table of their Type and Data
internal sealed class AnimClipResource : NativeResource, IHAnimClip
{
	public readonly record struct FloatTrack( string Set, string Channel, float[] Values );
	public readonly record struct SyncEvent( float Time, string Name );
	public readonly record struct ManagedEvent( float Time, float Duration, string Type, string Json );

	const string ManagedEventName = "AE_MANAGED_EVENT";

	readonly string skeletonName;
	readonly IHAnimSkeleton skeleton;
	readonly float frameRate;
	readonly bool additive, disableInterpolation;
	readonly Transform[][] frames;
	readonly Transform[] rootMotion;
	readonly FloatTrack[] floatTracks;
	readonly SyncEvent[] syncEvents;
	readonly ManagedEvent[] events;
	readonly KeyValues3Node[] eventData;

	public string Name { get; }

	public AnimClipResource( string name, string skeletonName, IHAnimSkeleton skeleton, float frameRate, bool additive, bool disableInterpolation,
		Transform[][] frames, Transform[] rootMotion, FloatTrack[] floatTracks, SyncEvent[] syncEvents, ManagedEvent[] events )
	{
		Name = name;
		this.skeletonName = skeletonName;
		this.skeleton = skeleton;
		this.frameRate = frameRate;
		this.additive = additive;
		this.disableInterpolation = disableInterpolation;
		this.frames = frames;
		this.rootMotion = rootMotion;
		this.floatTracks = floatTracks;
		this.syncEvents = syncEvents;
		this.events = events;

		// Handed out by GetEventData and owned here, as native's event data belongs to its clip
		eventData = events.Select( e =>
		{
			var node = new KeyValues3Node();
			node.Member( "Type", true ).SetString( e.Type );
			node.Member( "Data", true ).SetString( e.Json );
			return node;
		} ).ToArray();
	}

	protected override void OnFree()
	{
		foreach ( var node in eventData ) node.Free();
		base.OnFree();
	}

	float Duration => (frames.Length - 1) / frameRate;

	(int Frame, float Fraction) At( float cycle )
	{
		var position = Math.Clamp( float.IsFinite( cycle ) ? cycle : 0, 0, 1 ) * (frames.Length - 1);
		var frame = Math.Min( (int)position, frames.Length - 1 );
		return (frame, disableInterpolation || frame == frames.Length - 1 ? 0 : position - frame);
	}

	static Transform Blend( Transform a, Transform b, float t ) => t <= 0 ? a : Transform.Lerp( a, b, t, true );

	int IHAnimClip.GetNumFrames() => frames.Length;
	float IHAnimClip.GetDuration() => Duration;
	float IHAnimClip.GetFPS() => frameRate;
	bool IHAnimClip.IsAdditive() => additive;
	int IHAnimClip.GetNumTracks() => frames[0].Length;
	int IHAnimClip.GetNumSyncEvents() => syncEvents.Length;
	int IHAnimClip.GetNumEvents() => events.Length;
	string IHAnimClip.GetEventName( int index ) => (uint)index < (uint)events.Length ? ManagedEventName : "";

	IKeyValues3 IHAnimClip.GetEventData( int index, out float startTime, out float duration )
	{
		if ( (uint)index >= (uint)events.Length )
		{
			startTime = duration = 0;
			return null;
		}

		startTime = events[index].Time * Duration;
		duration = events[index].Duration * Duration;
		return eventData[index];
	}

	string IHAnimClip.GetSkeletonName() => skeletonName;
	IHAnimSkeleton IHAnimClip.GetSkeleton() => skeleton;
	bool IHAnimClip.IsBound() => skeleton is not null;

	bool IHAnimClip.GetFloatChannelValue( float percentageThrough, string set, string channel, out float value )
	{
		value = 0;
		var track = floatTracks.FirstOrDefault( t => string.Equals( t.Set, set, StringComparison.OrdinalIgnoreCase ) && string.Equals( t.Channel, channel, StringComparison.OrdinalIgnoreCase ) );
		if ( track.Values is not { Length: > 0 } values ) return false;

		var (frame, fraction) = At( percentageThrough );
		frame = Math.Min( frame, values.Length - 1 );
		value = fraction > 0 && frame + 1 < values.Length ? values[frame] + (values[frame + 1] - values[frame]) * fraction : values[frame];
		return true;
	}

	Transform IHAnimClip.GetBoneParentSpaceTransformS2( float percentageThrough, int boneIdx )
	{
		if ( (uint)boneIdx >= (uint)frames[0].Length ) return Transform.Zero;
		var (frame, fraction) = At( percentageThrough );
		return Blend( frames[frame][boneIdx], frames[Math.Min( frame + 1, frames.Length - 1 )][boneIdx], fraction );
	}

	Transform IHAnimClip.GetRootMotionTransformS2( float percentageThrough )
	{
		var (frame, fraction) = At( percentageThrough );
		return Blend( rootMotion[frame], rootMotion[Math.Min( frame + 1, rootMotion.Length - 1 )], fraction );
	}

	float IHAnimClip.GetAverageLinearVelocity() => Duration > 0 ? (rootMotion[^1].Position - rootMotion[0].Position).Length / Duration : 0;
}

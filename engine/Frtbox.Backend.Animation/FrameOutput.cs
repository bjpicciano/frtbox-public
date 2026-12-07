using System;
using System.Collections.Generic;
using Sandbox;

namespace Frtbox.Backend.Animation;

internal sealed class FrameOutput
{
	public List<FiredEvent> Events { get; } = [];
	public Vector3 RootMotion { get; set; }

	public void Clear()
	{
		Events.Clear();
		RootMotion = Vector3.Zero;
	}

	// An event exactly at the start fired the step before
	public void Crossed( AnimationSequence clip, float start, float step, bool looping )
	{
		if ( clip is null || clip.Events.Count == 0 || step <= 0 ) return;

		var duration = clip.Duration;
		var end = start + step;
		if ( !looping || duration <= 0 )
		{
			end = MathF.Min( end, MathF.Max( duration, 0 ) );
			foreach ( var e in clip.Events )
				if ( e.Time > start && e.Time <= end ) Events.Add( new FiredEvent( e, clip, e.Time ) );
			return;
		}

		for ( var loop = 0f; loop <= end; loop += duration )
		{
			foreach ( var e in clip.Events )
			{
				var t = loop + e.Time;
				if ( t > start && t <= end ) Events.Add( new FiredEvent( e, clip, e.Time ) );
			}
		}
	}
}

internal readonly record struct FiredEvent( ClipEvent Event, AnimationSequence Clip, float Time )
{
	public float Cycle => Clip.Duration > 0 ? Time / Clip.Duration : 0;
}

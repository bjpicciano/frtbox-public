using System;
using System.Runtime.CompilerServices;
using Sandbox;

namespace Frtbox.Backend.Animation;

internal static class SequenceSampler
{
	static readonly ConditionalWeakTable<AnimationSequence, ConditionalWeakTable<AnimatedModelData, int[]>> bindings = new();

	public static int[] TrackBones( AnimatedModelData model, AnimationSequence sequence )
	{
		var perModel = bindings.GetValue( sequence, _ => new() );
		// Found without the factory, which captures the sequence: making it would allocate on every frame's lookup
		return perModel.TryGetValue( model, out var cached ) ? cached : Bind( perModel, model, sequence );
	}

	static int[] Bind( ConditionalWeakTable<AnimatedModelData, int[]> perModel, AnimatedModelData model, AnimationSequence sequence ) => perModel.GetValue( model, m =>
	{
		var tracks = sequence.Tracks;
		var bones = new int[tracks.Count];
		for ( var i = 0; i < bones.Length; i++ ) bones[i] = m.FindBone( tracks[i].Bone );
		return bones;
	} );

	public static void BindPose( AnimatedModelData model, Span<Transform> local )
	{
		var bones = model.Bones;
		for ( var i = 0; i < bones.Count; i++ ) local[i] = bones[i].Local;
	}

	public static void Sample( AnimatedModelData model, AnimationSequence sequence, float time, Span<Transform> local )
	{
		BindPose( model, local );

		var frames = Math.Max( sequence.FrameCount, 1 );
		var f = Math.Max( time, 0 ) * sequence.FrameRate;
		var f0 = Math.Min( (int)MathF.Floor( f ), frames - 1 );
		var f1 = Math.Min( f0 + 1, frames - 1 );
		var t = f0 == f1 ? 0 : Math.Clamp( f - f0, 0, 1 );

		var tracks = sequence.Tracks;
		var trackBones = TrackBones( model, sequence );
		for ( var i = 0; i < tracks.Count; i++ )
		{
			var bone = trackBones[i];
			if ( bone < 0 ) continue;

			var track = tracks[i];
			var bind = model.Bones[bone].Local;

			if ( sequence.Delta )
			{
				var position = track.Positions.Length > 0 ? Lerp( track.Positions, f0, f1, t ) : Vector3.Zero;
				var rotation = track.Rotations.Length > 0 ? Slerp( track.Rotations, f0, f1, t ) : Rotation.Identity;
				var scale = track.Scales.Length > 0 ? Lerp( track.Scales, f0, f1, t ) : Vector3.One;
				local[bone] = new Transform( bind.Position + position, bind.Rotation * rotation, bind.Scale * scale );
			}
			else
			{
				local[bone] = new Transform(
					track.Positions.Length > 0 ? Lerp( track.Positions, f0, f1, t ) : bind.Position,
					track.Rotations.Length > 0 ? Slerp( track.Rotations, f0, f1, t ) : bind.Rotation,
					track.Scales.Length > 0 ? Lerp( track.Scales, f0, f1, t ) : bind.Scale );
			}
		}
	}

	public static void Blend( Span<Transform> into, ReadOnlySpan<Transform> target, float weight )
	{
		if ( weight <= 0 ) return;
		if ( weight >= 1 )
		{
			target.CopyTo( into );
			return;
		}

		for ( var i = 0; i < into.Length; i++ ) into[i] = Transform.Lerp( into[i], target[i], weight, false );
	}

	static Vector3 Lerp( Vector3[] keys, int f0, int f1, float t )
	{
		var a = keys[Math.Min( f0, keys.Length - 1 )];
		var b = keys[Math.Min( f1, keys.Length - 1 )];
		return t == 0 ? a : Vector3.Lerp( a, b, t, false );
	}

	static Rotation Slerp( Rotation[] keys, int f0, int f1, float t )
	{
		var a = keys[Math.Min( f0, keys.Length - 1 )];
		var b = keys[Math.Min( f1, keys.Length - 1 )];
		return t == 0 ? a : Rotation.Slerp( a, b, t, false );
	}
}

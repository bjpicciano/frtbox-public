using System;
using Frtbox.Backend;
using Frtbox.Backend.Animation;
using Frtbox.Backend.Bindings;
using Sandbox;
using Sequence = Frtbox.Backend.Animation.AnimationSequence;

namespace Frtbox.Test.Animation;

sealed class TestModel( AnimatedModelData data, BBox? meshBounds = null ) : NativeResource, IIModel, IAnimatedModel
{
	public AnimatedModelData AnimationData => data;

	BBox IIModel.GetMeshBounds() => meshBounds ?? new BBox( new Vector3( -1 ), new Vector3( 1 ) );
}

static class Chain
{
	public const int Root = 0, Spine = 1, Head = 2;

	public static readonly Vector3 SpineOffset = new( 0, 0, 10 );
	public static readonly Vector3 HeadOffset = new( 5, 0, 0 );

	public static Rotation AboutZ( float degrees ) => Rotation.FromAxis( Vector3.Up, degrees );

	public static AnimatedModelData Data() => new(
		[
			new SkeletonBone( "root", -1, Transform.Zero ),
			new SkeletonBone( "spine", 0, new Transform( SpineOffset ) ),
			new SkeletonBone( "head", 1, new Transform( HeadOffset ) ),
		],
		[
			new Sequence
			{
				Name = "wave",
				FrameRate = 10,
				FrameCount = 3,
				Tracks =
				[
					new BoneTrack { Bone = "root", Positions = [Vector3.Zero, new( 10, 0, 0 ), new( 20, 0, 0 )] },
					new BoneTrack { Bone = "spine", Rotations = [AboutZ( 0 ), AboutZ( 90 ), AboutZ( 180 )] },
				],
			},
		],
		[] );

	public static Vector3 HeadPosition( Vector3 root, float spineDegrees ) => root + SpineOffset + HeadOffset * AboutZ( spineDegrees );
}

static class Check
{
	public static void Near( Vector3 expected, Vector3 actual, string what = null, float tolerance = 1e-3f )
	{
		if ( (expected - actual).Length > tolerance ) Assert.Fail( $"{what}: expected {expected}, got {actual}" );
	}

	public static void Near( Rotation expected, Rotation actual, string what = null, float toleranceDegrees = 0.05f )
	{
		// The angle of the rotation between them, from its vector part: acos of a dot product can't resolve hundredths of a degree in floats
		var between = System.Numerics.Quaternion.Concatenate( System.Numerics.Quaternion.Inverse( expected ), actual );
		var vector = new System.Numerics.Vector3( between.X, between.Y, between.Z ).Length();
		var degrees = 2 * MathF.Atan2( vector, MathF.Abs( between.W ) ) * 180 / MathF.PI;
		if ( degrees > toleranceDegrees ) Assert.Fail( $"{what}: expected {expected}, got {actual} ({degrees:0.###}° apart)" );
	}

	public static void Near( Transform expected, Transform actual, string what = null )
	{
		Near( expected.Position, actual.Position, $"{what} position" );
		Near( expected.Rotation, actual.Rotation, $"{what} rotation" );
		Near( expected.Scale, actual.Scale, $"{what} scale" );
	}
}

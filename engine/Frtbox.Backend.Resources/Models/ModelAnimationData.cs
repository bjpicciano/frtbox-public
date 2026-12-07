using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Animation;
using Sandbox;
using AnimationSequence = Frtbox.Backend.Animation.AnimationSequence;
using BoneTrack = Frtbox.Backend.Animation.BoneTrack;
using N = System.Numerics;

namespace Frtbox.Backend.Resources;

internal sealed partial class ModelResource : IAnimatedModel
{
	AnimatedModelData animation;
	int animationFor = -1;

	AnimatedModelData IAnimatedModel.AnimationData
	{
		get
		{
			lock ( this )
			{
				if ( animationFor != Version )
				{
					animation = Animation( Data );
					animationFor = Version;
				}
				return animation;
			}
		}
	}

	static AnimatedModelData Animation( Frtbox.Import.Models.ModelData data )
	{
		if ( AttachedAnimation.Of( data ) is { } attached ) return attached;
		if ( data.Bones.Count == 0 ) return null;
		var bones = data.Bones.Select( b => (b.Name, b.Parent, ToTransform( b.BindPose )) ).ToList();
		var sequences = data.Animations.Where( a => !a.Hidden ).Select( a => new AnimationSequence
		{
			Name = a.Name,
			FrameRate = a.FrameRate > 0 ? a.FrameRate : 30,
			FrameCount = Math.Max( a.FrameCount, 1 ),
			Looping = a.Looping,
			Delta = a.Delta,
			FadeInTime = a.FadeInTime,
			Tracks = [.. a.Tracks.Select( t => new BoneTrack
			{
				Bone = t.Bone,
				Positions = [.. t.Positions.Select( p => new Vector3( p.X, p.Y, p.Z ) )],
				Rotations = [.. t.Rotations.Select( q => new Rotation( q.X, q.Y, q.Z, q.W ) )],
				Scales = [.. t.Scales.Select( s => new Vector3( s.X, s.Y, s.Z ) )],
			} )],
		} ).ToList();
		int Bone( string name ) => data.Bones.FindIndex( b => string.Equals( b.Name, name, StringComparison.OrdinalIgnoreCase ) );
		var attachments = data.Attachments.Select( a => new ModelAttachmentPoint( a.Name, a.ParentBone.Length > 0 ? Bone( a.ParentBone ) : -1, ToTransform( a.Transform ), a.IgnoreRotation ) ).ToList();
		var animated = AnimatedModelData.FromModelSpace( bones, sequences, attachments, BoneBoxes( data, Bone ) );
		return data.MorphNames() is { Count: > 0 } morphs ? animated.WithFlexControllers( morphs ) : animated;
	}

	static List<RenderBoneBox> BoneBoxes( Frtbox.Import.Models.ModelData data, Func<string, int> bone )
	{
		var count = data.Bones.Count;
		var toBone = data.Bones.Select( b => N.Matrix4x4.Invert( b.BindPose, out var inv ) ? inv : N.Matrix4x4.Identity ).ToArray();
		var mins = Enumerable.Repeat( new N.Vector3( float.MaxValue ), count + 1 ).ToArray();
		var maxs = Enumerable.Repeat( new N.Vector3( float.MinValue ), count + 1 ).ToArray();

		void Add( int b, N.Vector3 position )
		{
			var p = b < 0 ? position : N.Vector3.Transform( position, toBone[b] );
			var k = b < 0 ? count : b;
			mins[k] = N.Vector3.Min( mins[k], p );
			maxs[k] = N.Vector3.Max( maxs[k], p );
		}

		foreach ( var mesh in data.Meshes )
		{
			var rigid = string.IsNullOrEmpty( mesh.ParentBone ) ? -1 : bone( mesh.ParentBone );
			foreach ( var surface in mesh.Surfaces )
			{
				var g = surface.Geometry;
				var per = g.BonesPerVertex;
				for ( var v = 0; v < g.Positions.Length; v++ )
				{
					var any = false;
					for ( var k = 0; k < per; k++ )
					{
						var i = v * per + k;
						if ( i >= g.BoneIndices.Length || i >= g.BoneWeights.Length || g.BoneWeights[i] <= 0 || (uint)g.BoneIndices[i] >= (uint)count ) continue;
						Add( g.BoneIndices[i], g.Positions[v] );
						any = true;
					}

					if ( !any ) Add( rigid, g.Positions[v] );
				}
			}
		}

		var boxes = new List<RenderBoneBox>();
		for ( var k = 0; k <= count; k++ )
			if ( mins[k].X <= maxs[k].X ) boxes.Add( new RenderBoneBox( k == count ? -1 : k, new Vector3( mins[k].X, mins[k].Y, mins[k].Z ), new Vector3( maxs[k].X, maxs[k].Y, maxs[k].Z ) ) );
		return boxes;
	}
}

internal sealed partial class RuntimeModel : IAnimatedModel
{
	AnimatedModelData animation;
	bool animationMade;

	AnimatedModelData IAnimatedModel.AnimationData
	{
		get
		{
			lock ( this )
			{
				if ( !animationMade )
				{
					animation = bones.Length == 0 ? null : new AnimatedModelData(
						[.. bones.Select( ( b, i ) => new SkeletonBone( b.Name, Array.FindIndex( bones, 0, i, x => string.Equals( x.Name, b.Parent, StringComparison.OrdinalIgnoreCase ) ), b.Local ) )],
						[.. animations.Select( a => new AnimationSequence { Name = a } )],
						[.. attachments.Select( a => new ModelAttachmentPoint( a.Name, BoneIndex( a.Parent ), a.Local ) )],
						[.. bones.Select( ( b, i ) => new RenderBoneBox( i, b.Bounds.Mins, b.Bounds.Maxs ) )] );
					animationMade = true;
				}
				return animation;
			}
		}
	}
}

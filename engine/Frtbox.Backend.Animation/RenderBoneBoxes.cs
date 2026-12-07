using System;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Animation;

// Without per-bone boxes each bone gets one as big as the whole bind-pose mesh, which never culls a visible pose
internal static unsafe class RenderBoneBoxes
{
	public static int Write( IIModel model, IntPtr dest, int max )
	{
		if ( model is null ) return 0;

		var data = (model as IAnimatedModel)?.AnimationData;
		var output = dest == IntPtr.Zero || max <= 0 ? Span<AnimationBoneBox>.Empty : new Span<AnimationBoneBox>( (void*)dest, max );

		if ( data is null || data.BoneCount == 0 )
		{
			var bounds = model.GetMeshBounds();
			if ( output.Length > 0 ) output[0] = new AnimationBoneBox { Bone = -2, Mins = bounds.Mins, Maxs = bounds.Maxs };
			return 1;
		}

		if ( data.BoneBoxes.Count > 0 )
		{
			var n = Math.Min( output.Length, data.BoneBoxes.Count );
			for ( var i = 0; i < n; i++ )
			{
				var b = data.BoneBoxes[i];
				output[i] = new AnimationBoneBox { Bone = b.Bone, Mins = b.Mins, Maxs = b.Maxs };
			}

			return data.BoneBoxes.Count;
		}

		var radius = new Vector3( Radius( model, data ) );
		var count = Math.Min( output.Length, data.BoneCount );
		for ( var i = 0; i < count; i++ ) output[i] = new AnimationBoneBox { Bone = i, Mins = -radius, Maxs = radius };
		return data.BoneCount;
	}

	static float Radius( IIModel model, AnimatedModelData data )
	{
		var r = 1f;
		foreach ( var bone in data.BindModel ) r = MathF.Max( r, bone.Position.Length );

		var bounds = model.GetMeshBounds();
		if ( bounds.Maxs.x >= bounds.Mins.x )
		{
			r = MathF.Max( r, bounds.Mins.Abs().Length );
			r = MathF.Max( r, bounds.Maxs.Abs().Length );
		}

		// A bone's box is centred on the bone, which may sit anywhere in the mesh: twice the reach covers it
		return r * 2;
	}
}

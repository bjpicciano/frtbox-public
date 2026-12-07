using System;
using Sandbox;

namespace Frtbox.Backend.Resources;

// Cull modes as native's (SceneTrace.UseRenderMeshes): 0 both faces, 1 back faces only, 2 front faces only.
internal sealed class ModelRayTrace( Vector3[] vertices, int[] indices )
{
	public bool Trace( in MeshTraceInput input, ref MeshTraceOutput output )
	{
		var start = input.start;
		var direction = input.end - input.start;
		var length = direction.Length;
		if ( length <= 0 ) return false;

		float best = float.MaxValue, bestU = 0, bestV = 0;
		int hit = -1;
		Vector3 normal = default;
		for ( int t = 0; t + 2 < indices.Length; t += 3 )
		{
			int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
			if ( (uint)i0 >= (uint)vertices.Length || (uint)i1 >= (uint)vertices.Length || (uint)i2 >= (uint)vertices.Length ) continue;
			var a = vertices[i0];
			var e1 = vertices[i1] - a;
			var e2 = vertices[i2] - a;

			// Möller-Trumbore; det > 0 when the segment meets the front face
			var p = direction.Cross( e2 );
			var det = e1.Dot( p );
			if ( MathF.Abs( det ) < 1e-12f ) continue;
			if ( input.cullMode == 2 && det < 0 || input.cullMode == 1 && det > 0 ) continue;
			var inverse = 1 / det;
			var s = start - a;
			var u = s.Dot( p ) * inverse;
			if ( u < 0 || u > 1 ) continue;
			var q = s.Cross( e1 );
			var v = direction.Dot( q ) * inverse;
			if ( v < 0 || u + v > 1 ) continue;
			var fraction = e2.Dot( q ) * inverse;
			if ( fraction < 0 || fraction > 1 || fraction >= best ) continue;
			best = fraction;
			hit = t / 3;
			(bestU, bestV) = (u, v);
			normal = e1.Cross( e2 );
		}
		if ( hit < 0 ) return false;

		output = default;
		output.distance = best * length;
		output.position = start + direction * best;
		output.normal = normal.Normal;
		output.transform = Transform.Zero;
		output.triangleIndex = hit;
		output.uv = new Vector2( 1 - bestU - bestV, bestU );
		return true;
	}
}

using System.Numerics;
using Frtbox.Import.Native;

namespace Frtbox.Import.Meshes;

public static class TangentGenerator
{
	public static unsafe bool Generate( MeshSurface surface )
	{
		int count = surface.VertexCount;
		if ( surface.Tangents.Length == count && count > 0 ) return true;
		if ( surface.UVs.Count == 0 || surface.UVs[0].Length != count || surface.Normals.Length != count || surface.Indices.Length < 3 || !AssetLib.IsAvailable ) return false;
		foreach ( var i in surface.Indices )
			if ( (uint)i >= (uint)count ) return false;

		AssetLib.EnsureLoaded();
		var tangents = new Vector4[count];
		fixed ( Vector3* p = surface.Positions )
		fixed ( Vector3* n = surface.Normals )
		fixed ( Vector2* uv = surface.UVs[0] )
		fixed ( int* ix = surface.Indices )
		fixed ( Vector4* t = tangents )
		{
			if ( AssetLib.frt_tangents( (float*)p, (float*)n, (float*)uv, ix, surface.Indices.Length - surface.Indices.Length % 3, (float*)t ) == 0 ) return false;
		}
		for ( int i = 0; i < count; i++ )
		{
			var dir = new Vector3( tangents[i].X, tangents[i].Y, tangents[i].Z );
			// MikkTSpace takes V up the image; ours runs down it, so its sign flips
			tangents[i] = new Vector4( FbxMeshLoader.SafeNormalize( dir ), tangents[i].W < 0 ? 1 : -1 );
		}
		surface.Tangents = tangents;
		return true;
	}
}

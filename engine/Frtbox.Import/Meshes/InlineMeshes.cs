using System.Numerics;
using Frtbox.Assets.Models;

namespace Frtbox.Import.Meshes;

// Fanning from the first corner is exact for the convex polygons editor tools write.
public static class InlineMeshes
{
	public static List<(MeshSurface Surface, string Material)> Build( InlineMeshSource mesh, ModelTransform transform )
	{
		var positions = mesh.VertexStream( "position" );
		var normals = mesh.FaceVertexStream( "normal" ) ?? mesh.VertexStream( "normal" );
		bool normalsPerCorner = normals is not null && mesh.FaceVertexStream( "normal" ) is not null;
		var texcoords = mesh.FaceVertexStream( "texcoord" ) ?? mesh.VertexStream( "texcoord" );
		bool uvPerCorner = texcoords is not null && mesh.FaceVertexStream( "texcoord" ) is not null;
		if ( positions is null || positions.Components < 3 ) return [];
		// A stream with too few components per element is ignored rather than read past its end.
		if ( normals is { Components: < 3 } ) normals = null;
		if ( texcoords is { Components: < 2 } ) texcoords = null;

		bool mirrored = ( transform.MirrorX ? 1 : 0 ) + ( transform.MirrorY ? 1 : 0 ) + ( transform.MirrorZ ? 1 : 0 ) is 1 or 3;
		var mirror = new Vector3( transform.MirrorX ? -1 : 1, transform.MirrorY ? -1 : 1, transform.MirrorZ ? -1 : 1 );
		var builders = new Dictionary<int, Builder>();
		int corner = 0;
		foreach ( var face in mesh.Faces )
		{
			if ( !builders.TryGetValue( face.Group, out var b ) ) builders[face.Group] = b = new Builder();
			var ids = new int[face.Vertices.Length];
			for ( int i = 0; i < face.Vertices.Length; i++, corner++ )
			{
				int v = face.Vertices[i];
				var p = transform.Point( Read3( positions, v ) );
				int ni = normalsPerCorner ? corner : v;
				var n = normals is not null && ni < normals.Count ? Read3( normals, ni ) * mirror : Vector3.Zero;
				int ti = uvPerCorner ? corner : v;
				var uv = texcoords is not null && ti < texcoords.Count ? new Vector2( texcoords.Values[ti * texcoords.Components], texcoords.Values[ti * texcoords.Components + 1] ) : Vector2.Zero;
				ids[i] = b.Add( v, p, n, uv );
			}
			for ( int i = 1; i + 1 < ids.Length; i++ )
			{
				if ( mirrored ) b.Indices.AddRange( [ids[0], ids[i + 1], ids[i]] );
				else b.Indices.AddRange( [ids[0], ids[i], ids[i + 1]] );
			}
		}

		var result = new List<(MeshSurface, string)>();
		foreach ( var (group, b) in builders.OrderBy( x => x.Key ) )
		{
			var material = group >= 0 && group < mesh.FaceGroups.Count ? mesh.FaceGroups[group] : "";
			var surface = new MeshSurface
			{
				Material = material,
				Positions = [.. b.Positions],
				Normals = [.. b.Normals],
				UVs = texcoords is null ? [] : [[.. b.Uvs]],
				Indices = [.. b.Indices],
			};
			if ( normals is null || surface.Normals.Any( n => n == Vector3.Zero ) ) FlatNormals( surface );
			else for ( int i = 0; i < surface.Normals.Length; i++ ) surface.Normals[i] = FbxMeshLoader.SafeNormalize( surface.Normals[i] );
			if ( surface.Indices.Length > 0 ) result.Add( (surface, material) );
		}
		return result;
	}

	static Vector3 Read3( InlineMeshStream s, int i ) => new( s.Values[i * s.Components], s.Values[i * s.Components + 1], s.Components > 2 ? s.Values[i * s.Components + 2] : 0 );

	static void FlatNormals( MeshSurface s )
	{
		var sums = new Vector3[s.VertexCount];
		for ( int t = 0; t + 2 < s.Indices.Length; t += 3 )
		{
			var a = s.Positions[s.Indices[t]];
			var face = Vector3.Cross( s.Positions[s.Indices[t + 1]] - a, s.Positions[s.Indices[t + 2]] - a );
			sums[s.Indices[t]] += face;
			sums[s.Indices[t + 1]] += face;
			sums[s.Indices[t + 2]] += face;
		}
		for ( int i = 0; i < sums.Length; i++ )
			if ( s.Normals[i] == Vector3.Zero ) s.Normals[i] = FbxMeshLoader.SafeNormalize( sums[i] );
	}

	sealed class Builder
	{
		public readonly List<Vector3> Positions = [], Normals = [];
		public readonly List<Vector2> Uvs = [];
		public readonly List<int> Indices = [];
		readonly Dictionary<(int, Vector3, Vector2), int> lookup = [];

		public int Add( int vertex, Vector3 p, Vector3 n, Vector2 uv )
		{
			if ( lookup.TryGetValue( (vertex, n, uv), out int i ) ) return i;
			i = Positions.Count;
			Positions.Add( p );
			Normals.Add( n );
			Uvs.Add( uv );
			lookup[(vertex, n, uv)] = i;
			return i;
		}
	}
}

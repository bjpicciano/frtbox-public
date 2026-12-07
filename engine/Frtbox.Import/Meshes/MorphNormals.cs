using System.Numerics;

namespace Frtbox.Import.Meshes;

// Turning each vertex's normal with its smooth face normal keeps authored normals; joined by position and normal so a UV seam turns alike on both sides.
public static class MorphNormals
{
	public static MeshMorph Derive( MeshSurface surface, MeshMorph morph )
	{
		int n = surface.VertexCount;
		var offset = new Vector3[n];
		var moves = new bool[n];
		for ( int k = 0; k < morph.Vertices.Length; k++ )
		{
			if ( (uint)morph.Vertices[k] >= (uint)n ) continue;
			offset[morph.Vertices[k]] = morph.Positions[k];
			moves[morph.Vertices[k]] = true;
		}
		if ( surface.Normals.Length != n ) return Sparse( morph.Name, morph.DefaultWeight, offset, moves, null, null );

		var group = new int[n];
		var groups = new Dictionary<(Vector3, Vector3), int>();
		for ( int i = 0; i < n; i++ )
		{
			var key = (surface.Positions[i], surface.Normals[i]);
			if ( !groups.TryGetValue( key, out var g ) ) groups[key] = g = groups.Count;
			group[i] = g;
		}

		var before = new Vector3[groups.Count];
		var after = new Vector3[groups.Count];
		var touched = new bool[n];
		var indices = surface.Indices;
		for ( int t = 0; t + 2 < indices.Length; t += 3 )
		{
			int a = indices[t], b = indices[t + 1], c = indices[t + 2];
			if ( (uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n ) continue;
			var face = Vector3.Cross( surface.Positions[b] - surface.Positions[a], surface.Positions[c] - surface.Positions[a] );
			var moved = Vector3.Cross( surface.Positions[b] + offset[b] - surface.Positions[a] - offset[a], surface.Positions[c] + offset[c] - surface.Positions[a] - offset[a] );
			foreach ( var v in (ReadOnlySpan<int>)[a, b, c] )
			{
				before[group[v]] += face;
				after[group[v]] += moved;
			}
			if ( moves[a] || moves[b] || moves[c] ) touched[a] = touched[b] = touched[c] = true;
		}

		var turned = new Vector3[n];
		for ( int i = 0; i < n; i++ )
		{
			if ( !touched[i] ) continue;
			var from = before[group[i]];
			var to = after[group[i]];
			if ( from.LengthSquared() < 1e-20f || to.LengthSquared() < 1e-20f ) continue;
			var normal = Vector3.Transform( surface.Normals[i], Turn( Vector3.Normalize( from ), Vector3.Normalize( to ) ) );
			turned[i] = normal - surface.Normals[i];
		}
		return Sparse( morph.Name, morph.DefaultWeight, offset, moves, turned, touched );
	}

	static Quaternion Turn( Vector3 from, Vector3 to )
	{
		var axis = Vector3.Cross( from, to );
		float dot = Math.Clamp( Vector3.Dot( from, to ), -1, 1 );
		if ( axis.LengthSquared() < 1e-12f ) return Quaternion.Identity; // the same way, or flipped over, which a shape doesn't make of a smooth normal
		return Quaternion.CreateFromAxisAngle( Vector3.Normalize( axis ), MathF.Acos( dot ) );
	}

	static MeshMorph Sparse( string name, float weight, Vector3[] offset, bool[] moves, Vector3[]? turned, bool[]? touched )
	{
		var vertices = new List<int>();
		for ( int i = 0; i < offset.Length; i++ )
			if ( moves[i] || (touched is not null && touched[i] && turned![i].LengthSquared() > 1e-10f) ) vertices.Add( i );
		return new MeshMorph
		{
			Name = name,
			DefaultWeight = weight,
			Vertices = [.. vertices],
			Positions = [.. vertices.Select( i => offset[i] )],
			Normals = [.. vertices.Select( i => turned is null ? Vector3.Zero : turned[i] )],
		};
	}
}

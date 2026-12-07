using System.Numerics;

namespace Frtbox.Import.Meshes;

public static class MeshLimits
{
	// About 200 MiB of vertex data with tangents and two UV sets.
	public const int MaxVerticesPerSurface = 4_000_000;

	public const int MaxIndicesPerSurface = 12_000_000;

	public static void Sanitize( MeshScene scene )
	{
		foreach ( var part in scene.Parts )
		{
			for ( int i = part.Surfaces.Count - 1; i >= 0; i-- )
			{
				var s = part.Surfaces[i];
				if ( s.VertexCount > MaxVerticesPerSurface || s.Indices.Length > MaxIndicesPerSurface )
				{
					scene.Warnings.Add( $"{part.Name}: a surface with {s.VertexCount:N0} vertices and {s.Indices.Length:N0} indices is over the limit ({MaxVerticesPerSurface:N0} / {MaxIndicesPerSurface:N0}); dropped" );
					part.Surfaces.RemoveAt( i );
					continue;
				}
				if ( Clean( s ) is { } problem ) scene.Warnings.Add( $"{part.Name}: {problem}" );
				if ( s.Indices.Length == 0 ) part.Surfaces.RemoveAt( i );
			}
		}
		scene.Parts.RemoveAll( p => p.Surfaces.Count == 0 );
	}

	static bool Finite( Vector3 v ) => float.IsFinite( v.X ) && float.IsFinite( v.Y ) && float.IsFinite( v.Z );

	public static string? Clean( MeshSurface s )
	{
		var problems = new List<string>();
		int n = s.VertexCount;
		if ( s.Normals.Length != n ) { s.Normals = new Vector3[n]; problems.Add( "normal count didn't match" ); }
		if ( s.Tangents.Length != 0 && s.Tangents.Length != n ) { s.Tangents = []; problems.Add( "tangent count didn't match" ); }
		if ( s.Colors.Length != 0 && s.Colors.Length != n ) { s.Colors = []; problems.Add( "colour count didn't match" ); }
		s.UVs.RemoveAll( uv => uv.Length != n );
		if ( s.BonesPerVertex > 0 && ( s.BoneIndices.Length != n * s.BonesPerVertex || s.BoneWeights.Length != n * s.BonesPerVertex ) )
		{
			s.BonesPerVertex = 0;
			s.BoneIndices = [];
			s.BoneWeights = [];
			problems.Add( "bone weight count didn't match" );
		}

		var bad = new bool[n];
		int nonFinite = 0;
		for ( int i = 0; i < n; i++ )
			if ( !Finite( s.Positions[i] ) ) { bad[i] = true; nonFinite++; }

		var kept = new List<int>( s.Indices.Length );
		int dropped = 0;
		for ( int t = 0; t + 2 < s.Indices.Length; t += 3 )
		{
			int a = s.Indices[t], b = s.Indices[t + 1], c = s.Indices[t + 2];
			if ( (uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n || bad[a] || bad[b] || bad[c] ) { dropped++; continue; }
			kept.AddRange( [a, b, c] );
		}
		if ( s.Indices.Length % 3 != 0 ) problems.Add( $"{s.Indices.Length % 3} trailing indices ignored" );
		if ( dropped > 0 || s.Indices.Length % 3 != 0 )
		{
			if ( dropped > 0 ) problems.Add( $"{dropped} triangles with missing vertices or non-finite positions dropped" );
			s.Indices = [.. kept];
			Compact( s );
		}
		else if ( nonFinite > 0 ) Compact( s );

		int fixedValues = 0;
		for ( int i = 0; i < s.Normals.Length; i++ )
			if ( !Finite( s.Normals[i] ) || s.Normals[i] == Vector3.Zero ) { s.Normals[i] = Vector3.UnitZ; fixedValues++; }
		for ( int i = 0; i < s.Tangents.Length; i++ )
		{
			var t = s.Tangents[i];
			if ( !float.IsFinite( t.X ) || !float.IsFinite( t.Y ) || !float.IsFinite( t.Z ) || !float.IsFinite( t.W ) ) { s.Tangents[i] = new Vector4( 1, 0, 0, 1 ); fixedValues++; }
		}
		foreach ( var uv in s.UVs )
			for ( int i = 0; i < uv.Length; i++ )
				if ( !float.IsFinite( uv[i].X ) || !float.IsFinite( uv[i].Y ) ) { uv[i] = Vector2.Zero; fixedValues++; }
		for ( int i = 0; i < s.Colors.Length; i++ )
			if ( !float.IsFinite( s.Colors[i].X + s.Colors[i].Y + s.Colors[i].Z + s.Colors[i].W ) ) { s.Colors[i] = Vector4.One; fixedValues++; }
		if ( fixedValues > 0 ) problems.Add( $"{fixedValues} missing or non-finite normals, tangents, UVs or colours replaced" );
		if ( CleanMorphs( s ) is { } morphProblem ) problems.Add( morphProblem );
		return problems.Count == 0 ? null : string.Join( "; ", problems );
	}

	static string? CleanMorphs( MeshSurface s )
	{
		int dropped = 0;
		foreach ( var m in s.Morphs )
		{
			if ( m.Positions.Length != m.Vertices.Length ) { dropped += m.Vertices.Length; m.Vertices = []; m.Positions = []; m.Normals = []; continue; }
			if ( m.Normals.Length != m.Vertices.Length ) m.Normals = new Vector3[m.Vertices.Length];
			var keep = Enumerable.Range( 0, m.Vertices.Length ).Where( k => (uint)m.Vertices[k] < (uint)s.VertexCount && Finite( m.Positions[k] ) && Finite( m.Normals[k] ) ).ToArray();
			if ( keep.Length == m.Vertices.Length ) continue;
			dropped += m.Vertices.Length - keep.Length;
			m.Vertices = [.. keep.Select( k => m.Vertices[k] )];
			m.Positions = [.. keep.Select( k => m.Positions[k] )];
			m.Normals = [.. keep.Select( k => m.Normals[k] )];
		}
		s.Morphs.RemoveAll( m => m.Vertices.Length == 0 );
		return dropped > 0 ? $"{dropped} blend shape offsets of missing vertices or not finite dropped" : null;
	}

	static void Compact( MeshSurface s )
	{
		int n = s.VertexCount;
		var map = new int[n];
		Array.Fill( map, -1 );
		var order = new List<int>();
		foreach ( var i in s.Indices )
			if ( map[i] < 0 ) { map[i] = order.Count; order.Add( i ); }
		if ( order.Count == n ) return;
		T[] Pick<T>( T[] a ) => a.Length == 0 ? a : [.. order.Select( i => a[i] )];
		s.Positions = Pick( s.Positions );
		s.Normals = Pick( s.Normals );
		s.Tangents = Pick( s.Tangents );
		s.Colors = Pick( s.Colors );
		for ( int u = 0; u < s.UVs.Count; u++ ) s.UVs[u] = Pick( s.UVs[u] );
		if ( s.BonesPerVertex > 0 )
		{
			int k = s.BonesPerVertex;
			var bones = new int[order.Count * k];
			var weights = new float[order.Count * k];
			for ( int j = 0; j < order.Count; j++ )
			{
				Array.Copy( s.BoneIndices, order[j] * k, bones, j * k, k );
				Array.Copy( s.BoneWeights, order[j] * k, weights, j * k, k );
			}
			s.BoneIndices = bones;
			s.BoneWeights = weights;
		}
		s.Indices = [.. s.Indices.Select( i => map[i] )];
		foreach ( var m in s.Morphs )
		{
			var keep = Enumerable.Range( 0, m.Vertices.Length ).Where( k => (uint)m.Vertices[k] < (uint)n && map[m.Vertices[k]] >= 0 ).ToArray();
			m.Vertices = [.. keep.Select( k => map[m.Vertices[k]] )];
			m.Positions = [.. keep.Select( k => m.Positions[k] )];
			m.Normals = [.. keep.Select( k => m.Normals[k] )];
		}
	}
}

using System.Runtime.CompilerServices;

namespace Frtbox.Backend.Physics;

// Navmesh generation asks a mesh shape once per tile and large meshes span hundreds of tiles: scanning every triangle per tile dominated scene load
internal sealed class TriangleGrid
{
	const int MinTriangles = 256;
	const int TrianglesPerCell = 4;
	const int MaxCellsPerAxis = 512;

	static readonly ConditionalWeakTable<Vector3[], TriangleGrid> grids = new();

	readonly float minX, minY, cellX, cellY;
	readonly int nx, ny;
	readonly int[] cellStart;
	readonly int[] cellTriangles;
	readonly int triangleCount;

	[ThreadStatic] static int[] seen;
	[ThreadStatic] static int seenStamp;

	public static TriangleGrid For( Vector3[] vertices, int[] indices )
	{
		if ( vertices is null || indices is null || indices.Length / 3 < MinTriangles ) return null;
		if ( grids.TryGetValue( vertices, out var grid ) ) return grid;
		return grids.GetValue( vertices, v => new TriangleGrid( v, indices ) );
	}

	TriangleGrid( Vector3[] vertices, int[] indices )
	{
		triangleCount = indices.Length / 3;
		float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
		foreach ( var i in indices )
		{
			var v = vertices[i];
			x0 = MathF.Min( x0, v.x ); y0 = MathF.Min( y0, v.y );
			x1 = MathF.Max( x1, v.x ); y1 = MathF.Max( y1, v.y );
		}

		float width = MathF.Max( x1 - x0, 1e-3f ), height = MathF.Max( y1 - y0, 1e-3f );
		double cells = Math.Max( 1.0, (double)triangleCount / TrianglesPerCell );
		nx = Math.Clamp( (int)Math.Round( Math.Sqrt( cells * width / height ) ), 1, MaxCellsPerAxis );
		ny = Math.Clamp( (int)Math.Round( cells / nx ), 1, MaxCellsPerAxis );
		(minX, minY) = (x0, y0);
		(cellX, cellY) = (width / nx, height / ny);

		cellStart = new int[nx * ny + 1];
		for ( int t = 0; t < triangleCount; t++ )
		{
			Range( vertices, indices, t, out var cx0, out var cy0, out var cx1, out var cy1 );
			for ( int cy = cy0; cy <= cy1; cy++ )
				for ( int cx = cx0; cx <= cx1; cx++ ) cellStart[cy * nx + cx + 1]++;
		}

		for ( int c = 0; c < nx * ny; c++ ) cellStart[c + 1] += cellStart[c];
		cellTriangles = new int[cellStart[nx * ny]];
		var fill = (int[])cellStart.Clone();
		for ( int t = 0; t < triangleCount; t++ )
		{
			Range( vertices, indices, t, out var cx0, out var cy0, out var cx1, out var cy1 );
			for ( int cy = cy0; cy <= cy1; cy++ )
				for ( int cx = cx0; cx <= cx1; cx++ ) cellTriangles[fill[cy * nx + cx]++] = t;
		}
	}

	void Range( Vector3[] vertices, int[] indices, int t, out int cx0, out int cy0, out int cx1, out int cy1 )
	{
		Vector3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
		cx0 = CellX( MathF.Min( MathF.Min( a.x, b.x ), c.x ) );
		cx1 = CellX( MathF.Max( MathF.Max( a.x, b.x ), c.x ) );
		cy0 = CellY( MathF.Min( MathF.Min( a.y, b.y ), c.y ) );
		cy1 = CellY( MathF.Max( MathF.Max( a.y, b.y ), c.y ) );
	}

	int CellX( float x ) => Math.Clamp( (int)MathF.Floor( (x - minX) / cellX ), 0, nx - 1 );
	int CellY( float y ) => Math.Clamp( (int)MathF.Floor( (y - minY) / cellY ), 0, ny - 1 );

	public void Query( BBox box, List<int> triangles )
	{
		triangles.Clear();
		if ( box.Maxs.x < minX || box.Maxs.y < minY || box.Mins.x > minX + cellX * nx || box.Mins.y > minY + cellY * ny ) return;

		if ( seen is null || seen.Length < triangleCount ) { seen = new int[Math.Max( triangleCount, 1024 )]; seenStamp = 0; }
		if ( ++seenStamp == int.MaxValue ) { Array.Clear( seen ); seenStamp = 1; }

		int cx0 = CellX( box.Mins.x ), cx1 = CellX( box.Maxs.x ), cy0 = CellY( box.Mins.y ), cy1 = CellY( box.Maxs.y );
		int first = int.MaxValue, last = -1;
		for ( int cy = cy0; cy <= cy1; cy++ )
		{
			for ( int cx = cx0; cx <= cx1; cx++ )
			{
				int cell = cy * nx + cx;
				for ( int k = cellStart[cell]; k < cellStart[cell + 1]; k++ )
				{
					int t = cellTriangles[k];
					if ( seen[t] == seenStamp ) continue;
					seen[t] = seenStamp;
					triangles.Add( t );
					if ( t < first ) first = t;
					if ( t > last ) last = t;
				}
			}
		}

		int found = triangles.Count;
		if ( found < 2 ) return;
		if ( last - first + 1 <= found * Math.Max( 1, System.Numerics.BitOperations.Log2( (uint)found ) ) )
		{
			triangles.Clear();
			for ( int t = first; t <= last; t++ )
				if ( seen[t] == seenStamp ) triangles.Add( t );
		}
		else triangles.Sort();
	}
}

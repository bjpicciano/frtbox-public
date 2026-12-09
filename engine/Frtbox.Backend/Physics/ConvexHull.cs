using System;
using System.Collections.Generic;

namespace Frtbox.Backend.Physics;

internal sealed class ConvexHull
{
	public Vector3[] Vertices = [];
	public int[] Triangles = [];

	public bool IsValid => Triangles.Length >= 12;

	public static ConvexHull Build( ReadOnlySpan<Vector3> points )
	{
		var hull = new ConvexHull();
		if ( points.Length < 4 ) return hull;

		Vector3 min = points[0], max = points[0];
		foreach ( var p in points )
		{
			min = Vector3.Min( min, p );
			max = Vector3.Max( max, p );
		}
		var size = (max - min).Length;
		if ( !(size > 0) || float.IsNaN( size ) || float.IsInfinity( size ) ) return hull;
		var eps = size * 1e-5f;

		int i0 = 0, i1 = 0;
		for ( int i = 1; i < points.Length; i++ )
		{
			if ( points[i].x < points[i0].x ) i0 = i;
			if ( points[i].x > points[i1].x ) i1 = i;
		}

		if ( (points[i1] - points[i0]).Length < eps )
		{
			i0 = 0;
			i1 = Farthest( points, points[0] );
			if ( (points[i1] - points[i0]).Length < eps ) return hull;
		}

		int i2 = -1;
		float best = eps;
		var axis = points[i1] - points[i0];
		for ( int i = 0; i < points.Length; i++ )
		{
			var d = Vector3.Cross( axis, points[i] - points[i0] ).Length / axis.Length;
			if ( d > best ) { best = d; i2 = i; }
		}
		if ( i2 < 0 ) return hull;

		var n = Vector3.Cross( points[i1] - points[i0], points[i2] - points[i0] ).Normal;
		int i3 = -1;
		best = eps;
		for ( int i = 0; i < points.Length; i++ )
		{
			var d = MathF.Abs( Vector3.Dot( n, points[i] - points[i0] ) );
			if ( d > best ) { best = d; i3 = i; }
		}
		if ( i3 < 0 ) return hull;

		var pts = points.ToArray();
		var faces = new List<Face>();
		var edges = new Dictionary<(int, int), int>();
		var centroid = (pts[i0] + pts[i1] + pts[i2] + pts[i3]) * 0.25f;

		int AddFace( int a, int b, int c )
		{
			var normal = Vector3.Cross( pts[b] - pts[a], pts[c] - pts[a] );
			if ( Vector3.Dot( normal, pts[a] - centroid ) < 0 ) { (b, c) = (c, b); normal = -normal; }
			var length = normal.Length;
			var face = new Face { A = a, B = b, C = c, Normal = length > 0 ? normal / length : default };
			face.Offset = Vector3.Dot( face.Normal, pts[a] );
			faces.Add( face );
			var id = faces.Count - 1;
			edges[(a, b)] = id;
			edges[(b, c)] = id;
			edges[(c, a)] = id;
			return id;
		}

		void Assign( int point, List<int> candidates )
		{
			foreach ( var f in candidates )
			{
				var face = faces[f];
				var height = Vector3.Dot( face.Normal, pts[point] ) - face.Offset;
				if ( height <= eps ) continue;
				face.Outside ??= [];
				face.Outside.Add( point );
				if ( height > face.FarthestHeight ) { face.FarthestHeight = height; face.Farthest = point; }
				return;
			}
		}

		var initial = new List<int> { AddFace( i0, i1, i2 ), AddFace( i0, i1, i3 ), AddFace( i0, i2, i3 ), AddFace( i1, i2, i3 ) };
		for ( int pi = 0; pi < pts.Length; pi++ )
		{
			if ( pi == i0 || pi == i1 || pi == i2 || pi == i3 ) continue;
			Assign( pi, initial );
		}

		var pending = new Stack<int>( initial );
		var visible = new List<int>();
		var seen = new HashSet<int>();
		var horizon = new List<(int, int)>();
		var orphans = new List<int>();
		var created = new List<int>();
		while ( pending.Count > 0 )
		{
			var start = pending.Pop();
			var first = faces[start];
			if ( first.Dead || first.Outside is null || first.Outside.Count == 0 ) continue;
			var eye = first.Farthest;
			var eyePoint = pts[eye];

			visible.Clear();
			seen.Clear();
			horizon.Clear();
			var queue = new Stack<int>();
			queue.Push( start );
			seen.Add( start );
			while ( queue.Count > 0 )
			{
				var f = queue.Pop();
				visible.Add( f );
				var face = faces[f];
				foreach ( var (a, b) in new[] { (face.A, face.B), (face.B, face.C), (face.C, face.A) } )
				{
					if ( !edges.TryGetValue( (b, a), out var other ) ) continue;
					if ( seen.Contains( other ) ) continue;
					var neighbour = faces[other];
					if ( Vector3.Dot( neighbour.Normal, eyePoint ) - neighbour.Offset > eps )
					{
						seen.Add( other );
						queue.Push( other );
					}
					else
					{
						horizon.Add( (a, b) );
					}
				}
			}

			// A visible face's edge may have been taken as horizon before its other side was found visible, so only edges whose other side is not visible stay
			orphans.Clear();
			foreach ( var f in visible )
			{
				var face = faces[f];
				face.Dead = true;
				edges.Remove( (face.A, face.B) );
				edges.Remove( (face.B, face.C) );
				edges.Remove( (face.C, face.A) );
				if ( face.Outside is not null )
				{
					foreach ( var point in face.Outside ) if ( point != eye ) orphans.Add( point );
					face.Outside = null;
				}
			}

			created.Clear();
			foreach ( var (a, b) in horizon )
			{
				if ( edges.TryGetValue( (b, a), out var other ) && seen.Contains( other ) ) continue;
				created.Add( AddFace( a, b, eye ) );
			}

			foreach ( var point in orphans ) Assign( point, created );
			foreach ( var f in created ) if ( faces[f].Outside is { Count: > 0 } ) pending.Push( f );
		}

		var remap = new Dictionary<int, int>();
		var outVerts = new List<Vector3>();
		var tris = new List<int>();
		foreach ( var face in faces )
		{
			if ( face.Dead ) continue;
			tris.Add( Remap( face.A ) );
			tris.Add( Remap( face.B ) );
			tris.Add( Remap( face.C ) );
		}

		int Remap( int v )
		{
			if ( !remap.TryGetValue( v, out var index ) )
			{
				index = outVerts.Count;
				remap[v] = index;
				outVerts.Add( pts[v] );
			}
			return index;
		}

		hull.Vertices = [.. outVerts];
		hull.Triangles = [.. tris];
		return hull;
	}

	sealed class Face
	{
		public int A, B, C;
		public Vector3 Normal;
		public float Offset;
		public List<int> Outside;
		public int Farthest = -1;
		public float FarthestHeight;
		public bool Dead;
	}

	static int Farthest( ReadOnlySpan<Vector3> points, Vector3 from )
	{
		int best = 0;
		float bestDistance = -1;
		for ( int i = 0; i < points.Length; i++ )
		{
			var d = (points[i] - from).LengthSquared;
			if ( d > bestDistance ) { bestDistance = d; best = i; }
		}
		return best;
	}

	public static ConvexHull Box( Vector3 extents )
	{
		var e = extents;
		var hull = new ConvexHull
		{
			Vertices =
			[
				new( -e.x, -e.y, -e.z ), new( e.x, -e.y, -e.z ), new( e.x, e.y, -e.z ), new( -e.x, e.y, -e.z ),
				new( -e.x, -e.y, e.z ), new( e.x, -e.y, e.z ), new( e.x, e.y, e.z ), new( -e.x, e.y, e.z ),
			],
			Triangles =
			[
				0, 2, 1, 0, 3, 2,
				4, 5, 6, 4, 6, 7,
				0, 1, 5, 0, 5, 4,
				2, 3, 7, 2, 7, 6,
				0, 4, 7, 0, 7, 3,
				1, 2, 6, 1, 6, 5,
			],
		};
		return hull;
	}

	// Native addresses half-edges with 8-bit indices
	public const int MaxHalfEdges = 256;

	// Coplanar triangles merged into polygon faces, as native counts half-edges
	public int HalfEdgeCount() => Edges().Count * 2;

	Vector3 Normal( int face )
	{
		var a = Vertices[Triangles[face * 3]];
		return Vector3.Cross( Vertices[Triangles[face * 3 + 1]] - a, Vertices[Triangles[face * 3 + 2]] - a ).Normal;
	}

	// The edges of the polygon faces, as native's hull has them: not the diagonals its triangles put across a flat face
	public List<(int, int)> Edges()
	{
		var faces = new Dictionary<(int, int), int>();
		for ( int t = 0; t < Triangles.Length; t += 3 )
			for ( int k = 0; k < 3; k++ )
				faces[(Triangles[t + k], Triangles[t + (k + 1) % 3])] = t / 3;

		var edges = new List<(int, int)>();
		foreach ( var ((a, b), face) in faces )
		{
			var twin = faces.TryGetValue( (b, a), out var other );
			if ( twin && a > b ) continue;
			if ( !twin || Vector3.Dot( Normal( face ), Normal( other ) ) < 1 - 1e-5f ) edges.Add( (a, b) );
		}
		return edges;
	}

	public float Volume()
	{
		float six = 0;
		for ( int t = 0; t < Triangles.Length; t += 3 )
			six += Vector3.Dot( Vertices[Triangles[t]], Vector3.Cross( Vertices[Triangles[t + 1]], Vertices[Triangles[t + 2]] ) );
		return MathF.Abs( six ) / 6;
	}

	public float SurfaceArea()
	{
		float twice = 0;
		for ( int t = 0; t < Triangles.Length; t += 3 )
			twice += Vector3.Cross( Vertices[Triangles[t + 1]] - Vertices[Triangles[t]], Vertices[Triangles[t + 2]] - Vertices[Triangles[t]] ).Length;
		return twice / 2;
	}

	// Of the solid, at uniform density
	public Vector3 Centroid()
	{
		Vector3 sum = default;
		float six = 0;
		for ( int t = 0; t < Triangles.Length; t += 3 )
		{
			Vector3 a = Vertices[Triangles[t]], b = Vertices[Triangles[t + 1]], c = Vertices[Triangles[t + 2]];
			var v = Vector3.Dot( a, Vector3.Cross( b, c ) );
			sum += (a + b + c) * v;
			six += v;
		}
		return MathF.Abs( six ) > 1e-12f ? sum / (six * 4) : default;
	}
}

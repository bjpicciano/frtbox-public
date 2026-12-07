namespace Frtbox.Backend.Physics;

internal static class ClosestPoint
{
	public static Vector3 OnBody( PhysicsBody body, Vector3 point )
	{
		var tx = body.Transform;
		var local = tx.PointToLocal( point );
		var best = local;
		var bestDistance = float.MaxValue;

		foreach ( var shape in body.Shapes )
		{
			var p = OnShape( shape, local );
			var d = (p - local).LengthSquared;
			if ( d < bestDistance )
			{
				bestDistance = d;
				best = p;
			}
		}

		return bestDistance == float.MaxValue ? point : tx.PointToWorld( best );
	}

	public static Vector3 OnShape( PhysicsShape shape, Vector3 p )
	{
		switch ( shape.Kind )
		{
			case ShapeKind.Sphere:
				return OnSphere( shape.Center, shape.Radius, p );
			case ShapeKind.Capsule:
				return OnSphere( OnSegment( shape.PointA, shape.PointB, p ), shape.Radius, p );
			case ShapeKind.Box:
				{
					var lp = shape.Local.PointToLocal( p );
					var e = shape.Extents;
					var clamped = new Vector3( Math.Clamp( lp.x, -e.x, e.x ), Math.Clamp( lp.y, -e.y, e.y ), Math.Clamp( lp.z, -e.z, e.z ) );
					return shape.Local.PointToWorld( clamped );
				}
		}

		var vertices = new List<Vector3>();
		var indices = new List<int>();
		shape.Triangulate( vertices, indices );
		if ( indices.Count < 3 ) return p;

		if ( shape.Kind == ShapeKind.Hull && Inside( vertices, indices, p ) ) return p;

		var best = p;
		var bestDistance = float.MaxValue;
		for ( int i = 0; i + 2 < indices.Count; i += 3 )
		{
			var q = OnTriangle( p, vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]] );
			var d = (q - p).LengthSquared;
			if ( d < bestDistance ) { bestDistance = d; best = q; }
		}

		return best;
	}

	static Vector3 OnSphere( Vector3 center, float radius, Vector3 p )
	{
		var d = p - center;
		var length = d.Length;
		return length <= radius ? p : center + d / length * radius;
	}

	public static Vector3 OnSegment( Vector3 a, Vector3 b, Vector3 p )
	{
		var ab = b - a;
		var denominator = ab.LengthSquared;
		if ( denominator <= 0 ) return a;
		var t = Math.Clamp( Vector3.Dot( p - a, ab ) / denominator, 0, 1 );
		return a + ab * t;
	}

	static bool Inside( List<Vector3> vertices, List<int> indices, Vector3 p )
	{
		for ( int i = 0; i + 2 < indices.Count; i += 3 )
		{
			var a = vertices[indices[i]];
			var n = Vector3.Cross( vertices[indices[i + 1]] - a, vertices[indices[i + 2]] - a );
			if ( Vector3.Dot( n, p - a ) > 0 ) return false;
		}

		return true;
	}

	// Ericson, Real-Time Collision Detection 5.1.5
	public static Vector3 OnTriangle( Vector3 p, Vector3 a, Vector3 b, Vector3 c )
	{
		var ab = b - a;
		var ac = c - a;
		var ap = p - a;
		float d1 = Vector3.Dot( ab, ap ), d2 = Vector3.Dot( ac, ap );
		if ( d1 <= 0 && d2 <= 0 ) return a;

		var bp = p - b;
		float d3 = Vector3.Dot( ab, bp ), d4 = Vector3.Dot( ac, bp );
		if ( d3 >= 0 && d4 <= d3 ) return b;

		float vc = d1 * d4 - d3 * d2;
		if ( vc <= 0 && d1 >= 0 && d3 <= 0 ) return a + ab * (d1 / (d1 - d3));

		var cp = p - c;
		float d5 = Vector3.Dot( ab, cp ), d6 = Vector3.Dot( ac, cp );
		if ( d6 >= 0 && d5 <= d6 ) return c;

		float vb = d5 * d2 - d1 * d6;
		if ( vb <= 0 && d2 >= 0 && d6 <= 0 ) return a + ac * (d2 / (d2 - d6));

		float va = d3 * d6 - d5 * d4;
		if ( va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0 ) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));

		float denominator = 1 / (va + vb + vc);
		return a + ab * (vb * denominator) + ac * (vc * denominator);
	}
}

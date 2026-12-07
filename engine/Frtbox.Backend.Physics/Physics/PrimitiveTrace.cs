namespace Frtbox.Backend.Physics;

// Box and capsule trace shapes are treated as their bounding sphere
internal static class PrimitiveTrace
{
	static PhysicsTrace.Result Miss( in PhysicsTrace.Request r ) => new() { StartPos = r.StartPos, EndPos = r.EndPos, HitPos = r.EndPos, Fraction = 1, TriangleIndex = -1 };

	static float RadiusOf( in PhysicsTrace.Request r ) => r.StartShape.Type switch
	{
		PhysicsTrace.Request.ShapeType.Sphere => MathF.Max( r.StartShape.Radius.x, 0 ),
		PhysicsTrace.Request.ShapeType.Box => ((r.StartShape.Maxs - r.StartShape.Mins) * 0.5f).Length,
		PhysicsTrace.Request.ShapeType.Capsule => (r.StartShape.Maxs - r.StartShape.Mins).Length * 0.5f + r.StartShape.Radius.x,
		_ => MathF.Max( r.StartShape.Radius.x, (r.StartShape.Maxs - r.StartShape.Mins).Length * 0.5f ),
	};

	public static PhysicsTrace.Result Capsule( in PhysicsTrace.Request request, Capsule capsule, Transform tx )
	{
		var result = Miss( request );
		var start = tx.PointToLocal( request.StartPos );
		var end = tx.PointToLocal( request.EndPos );
		var radius = capsule.Radius + RadiusOf( request );

		if ( !RayCapsule( start, end - start, capsule.CenterA, capsule.CenterB, radius, out var t, out var normal, out var solid ) ) return result;
		return Hit( request, tx, t, start + (end - start) * t - normal * RadiusOf( request ), normal, solid );
	}

	public static PhysicsTrace.Result Box( in PhysicsTrace.Request request, BBox box, Transform tx )
	{
		var result = Miss( request );
		var start = tx.PointToLocal( request.StartPos );
		var end = tx.PointToLocal( request.EndPos );
		var r = RadiusOf( request );
		var inflated = new BBox( box.Mins - r, box.Maxs + r );

		if ( inflated.Contains( start ) ) return Hit( request, tx, 0, start, default, true );

		var delta = end - start;
		float tMin = 0, tMax = 1;
		var normal = Vector3.Zero;
		for ( int axis = 0; axis < 3; axis++ )
		{
			var s = start[axis];
			var d = delta[axis];
			if ( MathF.Abs( d ) < 1e-9f )
			{
				if ( s < inflated.Mins[axis] || s > inflated.Maxs[axis] ) return result;
				continue;
			}

			var t1 = (inflated.Mins[axis] - s) / d;
			var t2 = (inflated.Maxs[axis] - s) / d;
			var n = -1f;
			if ( t1 > t2 ) { (t1, t2) = (t2, t1); n = 1; }
			if ( t1 > tMin )
			{
				tMin = t1;
				normal = Vector3.Zero;
				normal[axis] = n;
			}
			tMax = MathF.Min( tMax, t2 );
			if ( tMin > tMax ) return result;
		}

		return Hit( request, tx, tMin, start + delta * tMin - normal * r, normal, false );
	}

	static PhysicsTrace.Result Hit( in PhysicsTrace.Request request, Transform tx, float fraction, Vector3 localPoint, Vector3 localNormal, bool solid )
	{
		var result = Miss( request );
		result.Fraction = fraction;
		result.EndPos = Vector3.Lerp( request.StartPos, request.EndPos, fraction );
		result.HitPos = tx.PointToWorld( localPoint );
		result.Normal = tx.Rotation * localNormal;
		result.StartedInSolid = solid ? (byte)1 : (byte)0;
		return result;
	}

	public static bool RayCapsule( Vector3 origin, Vector3 delta, Vector3 a, Vector3 b, float radius, out float t, out Vector3 normal, out bool solid )
	{
		t = 0;
		normal = default;
		solid = false;

		var closest = ClosestPoint.OnSegment( a, b, origin );
		if ( (origin - closest).LengthSquared <= radius * radius )
		{
			solid = true;
			return true;
		}

		var best = float.MaxValue;
		var axis = b - a;
		var axisLength = axis.Length;
		if ( axisLength > 1e-6f )
		{
			var n = axis / axisLength;
			var m = origin - a;
			var dPerp = delta - n * Vector3.Dot( delta, n );
			var mPerp = m - n * Vector3.Dot( m, n );
			var qa = Vector3.Dot( dPerp, dPerp );
			var qb = 2 * Vector3.Dot( mPerp, dPerp );
			var qc = Vector3.Dot( mPerp, mPerp ) - radius * radius;
			var disc = qb * qb - 4 * qa * qc;
			if ( qa > 1e-12f && disc >= 0 )
			{
				var tc = (-qb - MathF.Sqrt( disc )) / (2 * qa);
				var along = Vector3.Dot( m + delta * tc, n );
				if ( tc >= 0 && tc <= 1 && along >= 0 && along <= axisLength ) best = tc;
			}
		}

		foreach ( var center in stackalloc[] { a, b } )
		{
			var m = origin - center;
			var qa = Vector3.Dot( delta, delta );
			var qb = 2 * Vector3.Dot( m, delta );
			var qc = Vector3.Dot( m, m ) - radius * radius;
			var disc = qb * qb - 4 * qa * qc;
			if ( qa <= 1e-12f || disc < 0 ) continue;
			var ts = (-qb - MathF.Sqrt( disc )) / (2 * qa);
			if ( ts >= 0 && ts <= 1 && ts < best ) best = ts;
		}

		if ( best > 1 ) return false;
		t = best;
		var p = origin + delta * t;
		normal = (p - ClosestPoint.OnSegment( a, b, p )).Normal;
		return true;
	}
}

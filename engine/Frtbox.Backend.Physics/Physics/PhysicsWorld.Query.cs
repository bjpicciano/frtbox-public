using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Frtbox.Box3D;
using static Frtbox.Backend.Physics.Box3DRuntime;

namespace Frtbox.Backend.Physics;

// Box3D's overlap query counts touching as overlapping
partial class PhysicsWorld
{
	sealed unsafe class OverlapQuery
	{
		[ThreadStatic] static OverlapQuery current;

		public PhysicsWorld World;
		public QueryResult Result;
		public HashSet<PhysicsShape> Seen = [];
		public ushort Sets;
		public PhysicsBody Target;
		public bool Found;
		public Exception Failure;
		readonly GCHandle handle;
		bool busy;

		OverlapQuery() => handle = GCHandle.Alloc( this );

		public void* Context => (void*)GCHandle.ToIntPtr( handle );

		public static OverlapQuery Begin( PhysicsWorld world )
		{
			var q = current is { busy: false } c ? c : new OverlapQuery();
			current ??= q;
			q.busy = true;
			q.World = world;
			q.Result = null;
			q.Seen.Clear();
			q.Sets = 0;
			q.Target = null;
			q.Found = false;
			q.Failure = null;
			return q;
		}

		public void End()
		{
			busy = false;
			World = null;
			Result = null;
			Target = null;
			Seen.Clear();
			if ( Failure is { } e ) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture( e ).Throw();
		}

		public static OverlapQuery From( void* context ) => (OverlapQuery)GCHandle.FromIntPtr( (nint)context ).Target;
	}

	// objectSets: 1 static, 2 dynamic, 4 keyframed
	unsafe void Overlap( QueryResult result, Vector3 origin, ReadOnlySpan<Vector3> points, float radius, ushort objectSets )
	{
		if ( !BeginQuery() ) return;
		var q = OverlapQuery.Begin( this );
		try
		{
			q.Result = result;
			q.Sets = objectSets;
			foreach ( var s in result.Shapes ) q.Seen.Add( s );
			Span<b3Vec3> local = stackalloc b3Vec3[MaxProxyPoints];
			var count = Math.Min( points.Length, MaxProxyPoints );
			for ( int i = 0; i < count; i++ ) local[i] = V( points[i] );
			fixed ( b3Vec3* p = local )
			{
				var proxy = new b3ShapeProxy { points = p, count = count, radius = radius };
				B3.b3World_OverlapShape( Id, V( origin ), &proxy, CollisionFilter.Query, &OnOverlap, q.Context );
			}
		}
		finally
		{
			EndQuery();
			q.End();
		}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe CBool OnOverlap( b3ShapeId id, void* context )
	{
		var q = OverlapQuery.From( context );
		try
		{
			var shape = q.World.ShapeOf( id );
			var body = shape?.Body;
			if ( body is null || !body.Enabled ) return true;
			var set = body.Type switch { PhysicsBodyType.Static => 1, PhysicsBodyType.Dynamic => 2, _ => 4 };
			if ( (q.Sets & set) == 0 ) return true;
			if ( q.Seen.Add( shape ) ) q.Result.Shapes.Add( shape );
			return true;
		}
		catch ( Exception e )
		{
			q.Failure ??= e;
			return false;
		}
	}

	void IIPhysicsWorld.Query( ICQueryResult result, Vector3 vCenter, float flRadius, ushort nObjectSetMask )
	{
		if ( result is not QueryResult r || !(flRadius >= 0) ) return;
		Overlap( r, vCenter, [Vector3.Zero], MathF.Max( flRadius, 0.001f ), nObjectSetMask );
	}

	void IIPhysicsWorld.Query( ICQueryResult result, BBox bounds, ushort nObjectSetMask )
	{
		if ( result is not QueryResult r ) return;
		var half = (bounds.Maxs - bounds.Mins) * 0.5f;
		Span<Vector3> corners = stackalloc Vector3[8];
		for ( int i = 0; i < 8; i++ ) corners[i] = new Vector3( (i & 1) != 0 ? half.x : -half.x, (i & 2) != 0 ? half.y : -half.y, (i & 4) != 0 ? half.z : -half.z );
		Overlap( r, bounds.Center, corners, 0, nObjectSetMask );
	}

	unsafe void IIPhysicsWorld.Query( ICQueryResult result, IntPtr pPoints, int nPoints, ushort nObjectSetMask )
	{
		if ( result is not QueryResult r || pPoints == IntPtr.Zero || nPoints < 4 ) return;
		var source = new ReadOnlySpan<Vector3>( (void*)pPoints, nPoints );
		var centre = Vector3.Zero;
		foreach ( var p in source ) centre += p;
		centre /= nPoints;

		// A hull of its points (a frustum's eight); past Box3D's 64 points, their bounding box
		Span<Vector3> relative = stackalloc Vector3[Math.Min( nPoints, MaxProxyPoints )];
		if ( nPoints <= MaxProxyPoints )
		{
			for ( int i = 0; i < nPoints; i++ ) relative[i] = source[i] - centre;
			Overlap( r, centre, relative, 0, nObjectSetMask );
			return;
		}

		var bounds = BBox.FromPoints( source.ToArray() );
		((IIPhysicsWorld)this).Query( result, bounds, nObjectSetMask );
	}

	internal unsafe bool Overlaps( PhysicsBody self, PhysicsBody other, Transform transform )
	{
		if ( !BeginQuery() ) return false;
		var q = OverlapQuery.Begin( this );
		try
		{
			q.Target = self;
			Span<b3Vec3> points = stackalloc b3Vec3[MaxProxyPoints];
			foreach ( var shape in other.Shapes )
			{
				if ( !shape.B3Created || !ConvexOf( shape.B3Shape, out var convex ) ) continue;
				var count = convex.ToProxy( points, transform, out var radius );
				fixed ( b3Vec3* p = points )
				{
					var proxy = new b3ShapeProxy { points = p, count = count, radius = radius };
					B3.b3World_OverlapShape( Id, V( transform.Position ), &proxy, CollisionFilter.Query, &OnOverlapTarget, q.Context );
				}

				if ( q.Found ) return true;
			}

			return false;
		}
		finally
		{
			EndQuery();
			q.End();
		}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe CBool OnOverlapTarget( b3ShapeId id, void* context )
	{
		var q = OverlapQuery.From( context );
		try
		{
			if ( q.World.ShapeOf( id )?.Body != q.Target ) return true;
			q.Found = true;
			return false;
		}
		catch ( Exception e )
		{
			q.Failure ??= e;
			return false;
		}
	}

	unsafe struct Convex
	{
		public b3ShapeType Type;
		public b3Sphere Sphere;
		public b3Capsule Capsule;
		public b3HullData* Hull;

		/// <summary> Box3D's collide functions take the higher-ranked shape first: hull, capsule, sphere. </summary>
		public readonly int Rank => Type switch { b3ShapeType.b3_hullShape => 2, b3ShapeType.b3_capsuleShape => 1, _ => 0 };

		public readonly int ToProxy( Span<b3Vec3> points, in Transform frame, out float radius )
		{
			var rotation = frame.Rotation;
			switch ( Type )
			{
				case b3ShapeType.b3_sphereShape:
					radius = Sphere.radius;
					points[0] = V( rotation * V( Sphere.center ) );
					return 1;
				case b3ShapeType.b3_capsuleShape:
					radius = Capsule.radius;
					points[0] = V( rotation * V( Capsule.center1 ) );
					points[1] = V( rotation * V( Capsule.center2 ) );
					return 2;
			}

			radius = 0;
			var source = (b3Vec3*)((byte*)Hull + Hull->pointOffset);
			var total = Hull->vertexCount;
			var step = Math.Max( 1, (total + MaxProxyPoints - 1) / MaxProxyPoints );
			var count = 0;
			for ( int i = 0; i < total && count < MaxProxyPoints; i += step ) points[count++] = V( rotation * V( source[i] ) );
			return count;
		}
	}

	static unsafe bool ConvexOf( b3ShapeId id, out Convex convex )
	{
		convex = new Convex { Type = B3.b3Shape_GetType( id ) };
		switch ( convex.Type )
		{
			case b3ShapeType.b3_sphereShape: convex.Sphere = B3.b3Shape_GetSphere( id ); return true;
			case b3ShapeType.b3_capsuleShape: convex.Capsule = B3.b3Shape_GetCapsule( id ); return true;
			case b3ShapeType.b3_hullShape: convex.Hull = B3.b3Shape_GetHull( id ); return convex.Hull is not null;
			default: return false;
		}
	}

	const int ManifoldCapacity = 16;

	static unsafe void Collide( in Convex a, in Convex b, b3Transform bToA, b3LocalManifold* m )
	{
		var simplex = default( b3SimplexCache );
		var sat = default( b3SATCache );
		var sphereB = b.Sphere;
		var capsuleB = b.Capsule;
		var sphereA = a.Sphere;
		var capsuleA = a.Capsule;
		switch ( (a.Type, b.Type) )
		{
			case (b3ShapeType.b3_sphereShape, b3ShapeType.b3_sphereShape ): B3.b3CollideSpheres( m, ManifoldCapacity, &sphereA, &sphereB, bToA ); break;
			case (b3ShapeType.b3_capsuleShape, b3ShapeType.b3_sphereShape ): B3.b3CollideCapsuleAndSphere( m, ManifoldCapacity, &capsuleA, &sphereB, bToA ); break;
			case (b3ShapeType.b3_capsuleShape, b3ShapeType.b3_capsuleShape ): B3.b3CollideCapsules( m, ManifoldCapacity, &capsuleA, &capsuleB, bToA ); break;
			case (b3ShapeType.b3_hullShape, b3ShapeType.b3_sphereShape ): B3.b3CollideHullAndSphere( m, ManifoldCapacity, a.Hull, &sphereB, bToA, &simplex ); break;
			case (b3ShapeType.b3_hullShape, b3ShapeType.b3_capsuleShape ): B3.b3CollideHullAndCapsule( m, ManifoldCapacity, a.Hull, &capsuleB, bToA, &simplex ); break;
			case (b3ShapeType.b3_hullShape, b3ShapeType.b3_hullShape ): B3.b3CollideHulls( m, ManifoldCapacity, a.Hull, b.Hull, bToA, &sat ); break;
		}
	}

	static b3Transform Relative( in Transform a, in Transform b ) => T( a.ToLocal( b ) );

	sealed unsafe class TriangleQuery
	{
		public Convex Self;
		public Transform SelfFrame, OtherFrame;
		public float Best;
		public Vector3 Direction;
	}

	internal unsafe bool Penetration( PhysicsBody self, PhysicsBody other, Transform transform, out Vector3 direction, out float distance )
	{
		direction = default;
		distance = 0;
		if ( !BeginQuery() ) return false;
		try
		{
			var selfFrame = self.Transform.WithScale( 1 );
			var otherFrame = transform.WithScale( 1 );
			var best = 0f;
			var bestDirection = Vector3.Zero;
			var points = stackalloc b3LocalManifoldPoint[ManifoldCapacity];

			foreach ( var s in self.Shapes )
			{
				if ( !s.B3Created || !ConvexOf( s.B3Shape, out var mine ) ) continue;
				foreach ( var o in other.Shapes )
				{
					if ( !o.B3Created ) continue;
					if ( ConvexOf( o.B3Shape, out var theirs ) )
					{
						var m = new b3LocalManifold { points = points };
						bool selfIsA = mine.Rank > theirs.Rank;
						if ( selfIsA ) Collide( mine, theirs, Relative( selfFrame, otherFrame ), &m );
						else Collide( theirs, mine, Relative( otherFrame, selfFrame ), &m );

						for ( int i = 0; i < m.pointCount; i++ )
						{
							var depth = -points[i].separation;
							if ( depth <= best ) continue;
							best = depth;
							// The normal points from A to B: self moves along it when other is A, against it when self is
							bestDirection = selfIsA ? selfFrame.Rotation * -V( m.normal ) : otherFrame.Rotation * V( m.normal );
						}

						continue;
					}

					PenetrateTriangles( o.B3Shape, mine, selfFrame, otherFrame, ref best, ref bestDirection );
				}
			}

			if ( best <= 0 ) return false;
			direction = bestDirection.Normal;
			distance = best;
			return true;
		}
		finally { EndQuery(); }
	}

	static unsafe void PenetrateTriangles( b3ShapeId id, in Convex self, in Transform selfFrame, in Transform otherFrame, ref float best, ref Vector3 bestDirection )
	{
		var type = B3.b3Shape_GetType( id );
		if ( type is not (b3ShapeType.b3_meshShape or b3ShapeType.b3_heightShape) ) return;

		Span<b3Vec3> points = stackalloc b3Vec3[MaxProxyPoints];
		var count = self.ToProxy( points, otherFrame.ToLocal( selfFrame ), out var radius );
		var inOther = otherFrame.ToLocal( selfFrame );
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		for ( int i = 0; i < count; i++ )
		{
			var p = inOther.Position + V( points[i] );
			min = Vector3.Min( min, p );
			max = Vector3.Max( max, p );
		}

		var bounds = new b3AABB { lowerBound = V( min - radius ), upperBound = V( max + radius ) };
		var query = new TriangleQuery { Self = self, SelfFrame = selfFrame, OtherFrame = otherFrame, Best = best, Direction = bestDirection };
		var handle = GCHandle.Alloc( query );
		try
		{
			if ( type == b3ShapeType.b3_meshShape )
			{
				var mesh = B3.b3Shape_GetMesh( id );
				B3.b3QueryMesh( &mesh, bounds, &OnTriangle, (void*)GCHandle.ToIntPtr( handle ) );
			}
			else
			{
				B3.b3QueryHeightField( B3.b3Shape_GetHeightField( id ), bounds, &OnTriangle, (void*)GCHandle.ToIntPtr( handle ) );
			}
		}
		finally { handle.Free(); }

		best = query.Best;
		bestDirection = query.Direction;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe CBool OnTriangle( b3Vec3 v1, b3Vec3 v2, b3Vec3 v3, int triangleIndex, void* context )
	{
		var q = (TriangleQuery)GCHandle.FromIntPtr( (nint)context ).Target;
		try
		{
			// The triangle in self's frame, where Box3D's triangle functions want it
			var toSelf = q.SelfFrame.ToLocal( q.OtherFrame );
			var triangle = stackalloc b3Vec3[3];
			triangle[0] = V( toSelf.PointToWorld( V( v1 ) ) );
			triangle[1] = V( toSelf.PointToWorld( V( v2 ) ) );
			triangle[2] = V( toSelf.PointToWorld( V( v3 ) ) );

			var points = stackalloc b3LocalManifoldPoint[ManifoldCapacity];
			var m = new b3LocalManifold { points = points };
			var simplex = default( b3SimplexCache );
			var sat = default( b3SATCache );
			var self = q.Self;
			switch ( self.Type )
			{
				case b3ShapeType.b3_sphereShape: B3.b3CollideTriangleAndSphere( &m, ManifoldCapacity, triangle, &self.Sphere ); break;
				case b3ShapeType.b3_capsuleShape: B3.b3CollideTriangleAndCapsule( &m, ManifoldCapacity, triangle, &self.Capsule, &simplex ); break;
				case b3ShapeType.b3_hullShape: B3.b3CollideTriangleAndHull( &m, ManifoldCapacity, triangle[0], triangle[1], triangle[2], self.Hull, &sat, false ); break;
			}

			for ( int i = 0; i < m.pointCount; i++ )
			{
				var depth = -points[i].separation;
				if ( depth <= q.Best ) continue;
				q.Best = depth;
				// The triangle is A: the normal points from it to self, the way self moves out
				q.Direction = q.SelfFrame.Rotation * V( m.normal );
			}
		}
		catch ( Exception )
		{
			return false;
		}

		return true;
	}
}

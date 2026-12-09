using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Frtbox.Box3D;
using static Frtbox.Backend.Physics.Box3DRuntime;
using Request = PhysicsTrace.Request;
using Result = PhysicsTrace.Result;

namespace Frtbox.Backend.Physics;

partial class PhysicsWorld
{
	// Box3D's linear slop, in inches
	internal const float LinearSlop = 0.005f * Units.InchesPerMetre;

	// Box3D's speculative distance: native's BuildBounds carry it, and upstream's colliders take it off again
	internal const float SpeculativeDistance = 4 * LinearSlop;

	const float SolidTolerance = LinearSlop;

	// B3_OVERLAP_SLOP
	const float OverlapSlop = 0.1f * LinearSlop;

	// Touching is not solid, any real overlap is, as native's traces answer: the player controller tests a pose with a trace that doesn't move
	const float StartSolidDepth = 0.001f;

	// Box3D's casts stop a slop short of polytopes and a slop into rounded shapes, so its cast only finds candidates, each resolved exactly
	const float CandidateMargin = 2 * LinearSlop;

	// Box3D's limit on a cast shape's points
	const int MaxProxyPoints = 64;

	static Result Miss( in Request request ) => new()
	{
		StartPos = request.StartPos,
		EndPos = request.EndPos,
		HitPos = request.EndPos,
		Fraction = 1,
		TriangleIndex = -1,
	};

	bool BeginQuery()
	{
		if ( IsDestroyed ) return false;
		FlushFromAnyThread();
		Lock.EnterReadLock();
		if ( HasWorld ) return true;
		Lock.ExitReadLock();
		return false;
	}

	void EndQuery() => Lock.ExitReadLock();

	internal Result Trace( in Request request )
	{
		var result = Miss( request );
		if ( !BeginQuery() ) return result;
		var q = Query.Begin( this, request, null );
		try
		{
			Run( q );
			if ( q.Hit ) result = q.Best;
		}
		finally
		{
			q.End();
			EndQuery();
		}

		q.ThrowIfFailed();
		return result;
	}

	internal void TraceAll( in Request request, List<Result> results )
	{
		if ( !BeginQuery() ) return;
		var start = results.Count;
		var q = Query.Begin( this, request, results );
		try
		{
			Run( q );
			if ( q.Sweep && q.Hit ) results.Add( q.Best );
			results.Sort( start, results.Count - start, ResultOrder.Instance );
		}
		finally
		{
			q.End();
			EndQuery();
		}

		q.ThrowIfFailed();
	}

	sealed class ResultOrder : IComparer<Result>
	{
		public static readonly ResultOrder Instance = new();
		public int Compare( Result a, Result b ) => a.Fraction.CompareTo( b.Fraction );
	}

	static bool IsRay( in Request request ) => request.StartShape.Type == Request.ShapeType.Sphere && !(request.StartShape.Radius.x > 0);

	sealed unsafe class Query
	{
		[ThreadStatic] static Query current;

		public PhysicsWorld World;
		public Request Request;
		public IntPtr IgnoreBody;
		public List<Result> All;
		public bool Sweep;
		public bool Hit;
		public Result Best;
		public Exception Failure;

		public Vector3 Origin;
		public Vector3 Motion;
		public readonly Proxy Cast = new(), SolidProxy = new(), StartProxy = new();
		public bool HasSolidProxy;

		public readonly Proxy LocalCast = new(), LocalSolid = new();
		public Vector3 LocalMotion;
		public float TriangleStart;
		public bool TriangleHit;
		public float TriangleFraction;
		public Vector3 TriangleNormal, TrianglePoint;
		public int TriangleIndex;
		public PhysicsShape SweepShape;
		public Transform SweepFrame;
		public readonly List<PhysicsShape> Solid = [];

		public bool Build( Proxy proxy, float shrink ) => SweepShape is null
			? TraceProxy( proxy, Request.StartShape, shrink )
			: BodyShapeProxy( proxy, SweepShape, SweepFrame, shrink );

		readonly GCHandle handle;
		bool busy;

		Query() => handle = GCHandle.Alloc( this );

		public void* Context => (void*)GCHandle.ToIntPtr( handle );

		public static Query Begin( PhysicsWorld world, in Request request, List<Result> all )
		{
			// A trace from inside a trace's filter callback gets a query of its own
			var q = current is { busy: false } c ? c : new Query();
			current ??= q;
			q.busy = true;
			q.World = world;
			q.Request = request;
			q.IgnoreBody = IntPtr.Zero;
			q.All = all;
			q.Sweep = false;
			q.Hit = false;
			q.Best = Miss( request );
			q.Failure = null;
			q.SweepShape = null;
			q.Solid.Clear();
			return q;
		}

		public void End()
		{
			busy = false;
			World = null;
			All = null;
			SweepShape = null;
			Solid.Clear();
		}

		public static Query From( void* context ) => (Query)GCHandle.FromIntPtr( (nint)context ).Target;

		public void ThrowIfFailed()
		{
			if ( Failure is { } e ) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture( e ).Throw();
		}

		public void Record( PhysicsShape shape, float fraction, Vector3 point, Vector3 normal, bool solid, int triangle, int surface = -1 )
		{
			if ( All is not null && !Sweep )
			{
				var r = Miss( Request );
				Fill( ref r, Request, shape, fraction, point, normal, solid, triangle, surface );
				All.Add( r );
				return;
			}

			if ( Hit && !(fraction < Best.Fraction) && !(solid && Best.StartedInSolid == 0) ) return;
			Fill( ref Best, Request, shape, fraction, point, normal, solid, triangle, surface );
			Hit = true;
		}

		public float Clip( float fraction ) => All is not null && !Sweep ? 1 : fraction;
	}

	void Run( Query q )
	{
		var request = q.Request;
		if ( Handles.Get<PhysicsBody>( request.Body.self ) is { } self )
		{
			q.Sweep = true;
			q.IgnoreBody = self.handle;
			SweepBody( q, self );
			return;
		}

		if ( IsRay( request ) ) CastRay( q );
		else CastShape( q );
	}

	unsafe void CastRay( Query q )
	{
		var delta = q.Request.EndPos - q.Request.StartPos;
		if ( delta.LengthSquared < 1e-12f ) return;
		B3.b3World_CastRay( Id, V( q.Request.StartPos ), V( delta ), CollisionFilter.Query, &OnRayHit, q.Context );
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe float OnRayHit( b3ShapeId id, b3Vec3 point, b3Vec3 normal, float fraction, ulong material, int triangle, int child, void* context )
	{
		var q = Query.From( context );
		try
		{
			var shape = q.World.ShapeOf( id );
			if ( shape is null || !Passes( shape, q.Request, q.IgnoreBody ) ) return -1;

			// Box3D reports a ray from inside a convex shape at fraction 0 with no normal
			var solid = fraction <= 0 && normal.x == 0 && normal.y == 0 && normal.z == 0;
			q.Record( shape, solid ? 0 : fraction, solid ? q.Request.StartPos : V( point ), solid ? default : V( normal ), solid, triangle, (int)material );
			return q.Clip( fraction );
		}
		catch ( Exception e )
		{
			q.Failure ??= e;
			return 0;
		}
	}

	sealed class Proxy
	{
		public readonly b3Vec3[] Points = new b3Vec3[MaxProxyPoints];
		public int Count;
		public float Radius;

		public ProxyShape Shape;

		public void Clear()
		{
			Count = 0;
			Radius = 0;
			Shape = ProxyShape.Other;
		}

		public void Add( Vector3 point ) => Points[Count++] = V( point );
	}

	enum ProxyShape { Other, Box, Capsule }

	static bool TraceProxy( Proxy q, in Request.Shape shape, float shrink )
	{
		var rotation = shape.StartRot;
		q.Clear();
		switch ( shape.Type )
		{
			case Request.ShapeType.Sphere:
				{
					var r = shape.Radius.x > 0 ? MathF.Max( shape.Radius.x - shrink, 0.001f ) : 0;
					if ( !(r > 0) ) return false;
					q.Add( default );
					q.Radius = r;
					return true;
				}
			case Request.ShapeType.Box:
				{
					var half = Vector3.Max( ((shape.Maxs - shape.Mins) * 0.5f).Abs() - shrink, 0.001f );
					var center = (shape.Mins + shape.Maxs) * 0.5f;
					q.Shape = ProxyShape.Box;
					for ( int i = 0; i < 8; i++ )
					{
						var corner = new Vector3( (i & 1) != 0 ? half.x : -half.x, (i & 2) != 0 ? half.y : -half.y, (i & 4) != 0 ? half.z : -half.z );
						q.Add( rotation * (center + corner) );
					}
					return true;
				}
			case Request.ShapeType.Capsule:
				{
					var r = shape.Radius.x > 0 ? MathF.Max( shape.Radius.x - shrink, 0.001f ) : 0;
					if ( !(r > 0) ) return false;
					q.Add( rotation * shape.Mins );
					q.Add( rotation * shape.Maxs );
					q.Radius = r;
					q.Shape = ProxyShape.Capsule;
					return true;
				}
			case Request.ShapeType.Cylinder:
				{
					var axis = shape.Maxs - shape.Mins;
					var length = axis.Length;
					var up = length > 1e-5f ? axis / length : Vector3.Up;
					var inset = length > 2 * shrink ? up * shrink : Vector3.Zero;
					var bottom = shape.Mins + inset;
					var top = shape.Maxs - inset;
					var r1 = shape.Radius.x - shrink;
					var r2 = shape.Radius.y - shrink;
					if ( !(shape.Radius.x > 0) && !(shape.Radius.y > 0) ) return false;
					var side = MathF.Abs( up.z ) < 0.9f ? Vector3.Cross( up, Vector3.Up ).Normal : Vector3.Cross( up, Vector3.Forward ).Normal;
					var other = Vector3.Cross( up, side );
					AddRing( q, rotation, bottom, side, other, r1 );
					AddRing( q, rotation, top, side, other, r2 );
					return q.Count >= 2;
				}
		}

		return false;
	}

	const int RingPoints = 16;

	static void AddRing( Proxy q, Rotation rotation, Vector3 center, Vector3 side, Vector3 other, float radius )
	{
		if ( !(radius > 0) )
		{
			q.Add( rotation * center );
			return;
		}

		for ( int i = 0; i < RingPoints; i++ )
		{
			var angle = i * (MathF.PI * 2 / RingPoints);
			q.Add( rotation * (center + (side * MathF.Cos( angle ) + other * MathF.Sin( angle )) * radius) );
		}
	}

	unsafe void CastShape( Query q )
	{
		q.Origin = q.Request.StartPos;
		q.Motion = q.Request.EndPos - q.Request.StartPos;
		if ( !q.Build( q.Cast, 0 ) ) return;

		q.HasSolidProxy = q.Build( q.SolidProxy, SolidTolerance );
		if ( q.Build( q.StartProxy, OverlapSlop + StartSolidDepth ) )
		{
			fixed ( b3Vec3* points = q.StartProxy.Points )
			{
				var proxy = new b3ShapeProxy { points = points, count = q.StartProxy.Count, radius = q.StartProxy.Radius };
				B3.b3World_OverlapShape( Id, V( q.Origin ), &proxy, CollisionFilter.Query, &OnSolid, q.Context );
			}

			foreach ( var shape in q.Solid ) q.Record( shape, 0, q.Origin, default, true, -1 );
			if ( q.Solid.Count > 0 && q.All is null ) return;
		}

		if ( q.Motion.LengthSquared < 1e-12f ) return;

		fixed ( b3Vec3* points = q.Cast.Points )
		{
			var proxy = new b3ShapeProxy { points = points, count = q.Cast.Count, radius = q.Cast.Radius + CandidateMargin };
			B3.b3World_CastShape( Id, V( q.Origin ), &proxy, V( q.Motion ), CollisionFilter.Query, &OnShapeHit, q.Context );
		}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe CBool OnSolid( b3ShapeId id, void* context )
	{
		var q = Query.From( context );
		try
		{
			var shape = q.World.ShapeOf( id );
			if ( shape is not null && Passes( shape, q.Request, q.IgnoreBody ) && !q.Solid.Contains( shape ) ) q.Solid.Add( shape );
			return true;
		}
		catch ( Exception e )
		{
			q.Failure ??= e;
			return false;
		}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe float OnShapeHit( b3ShapeId id, b3Vec3 point, b3Vec3 normal, float fraction, ulong material, int triangle, int child, void* context )
	{
		var q = Query.From( context );
		try
		{
			var shape = q.World.ShapeOf( id );
			if ( shape is null || q.Solid.Contains( shape ) || !Passes( shape, q.Request, q.IgnoreBody ) ) return -1;

			// Box3D's fraction is where the grown shape meets it, never later than the trace shape does; its material is
			// the surface only when the trace meets the same triangle
			var found = triangle;
			if ( !Resolve( q, id, MathF.Max( 0, fraction ), out fraction, out var at, out var n, out triangle ) ) return -1;
			var surface = triangle == found ? (int)material : -1;
			q.Record( shape, fraction, at, n, false, triangle, surface );
			return q.Clip( fraction );
		}
		catch ( Exception e )
		{
			q.Failure ??= e;
			return 0;
		}
	}

	static unsafe bool Resolve( Query q, b3ShapeId id, float start, out float fraction, out Vector3 point, out Vector3 normal, out int triangle )
	{
		fraction = 1;
		point = default;
		normal = default;
		triangle = -1;

		var body = B3.b3Body_GetTransform( B3.b3Shape_GetBody( id ) );
		var bodyRotation = Q( body.q );
		var bodyPosition = V( body.p );
		var inverse = bodyRotation.Inverse;
		ToLocal( q, q.Cast, q.LocalCast, inverse, bodyPosition );
		if ( q.HasSolidProxy ) ToLocal( q, q.SolidProxy, q.LocalSolid, inverse, bodyPosition );
		else q.LocalSolid.Clear();
		q.LocalMotion = inverse * q.Motion;

		bool hit;
		Vector3 n, p;
		switch ( B3.b3Shape_GetType( id ) )
		{
			case b3ShapeType.b3_sphereShape:
				{
					var sphere = B3.b3Shape_GetSphere( id );
					hit = Advance( q, new b3ShapeProxy { points = &sphere.center, count = 1, radius = sphere.radius }, null, 0, start, default, out fraction, out n, out p );
					break;
				}
			case b3ShapeType.b3_capsuleShape:
				{
					var capsule = B3.b3Shape_GetCapsule( id );
					hit = Advance( q, new b3ShapeProxy { points = &capsule.center1, count = 2, radius = capsule.radius }, null, 0, start, default, out fraction, out n, out p );
					break;
				}
			case b3ShapeType.b3_hullShape:
				{
					var hull = B3.b3Shape_GetHull( id );
					var points = (b3Vec3*)((byte*)hull + hull->pointOffset);
					var planes = hull->planeOffset != 0 ? (b3Plane*)((byte*)hull + hull->planeOffset) : null;
					hit = Advance( q, new b3ShapeProxy { points = points, count = hull->vertexCount, radius = 0 }, planes, planes is null ? 0 : hull->faceCount, start, default, out fraction, out n, out p );
					break;
				}
			case b3ShapeType.b3_meshShape:
			case b3ShapeType.b3_heightShape:
				hit = ResolveTriangles( q, id, start, out fraction, out n, out p, out triangle );
				break;
			default:
				return false;
		}

		if ( !hit ) return false;
		normal = bodyRotation * n;
		point = bodyPosition + bodyRotation * p;
		return true;
	}

	static void ToLocal( Query q, Proxy from, Proxy to, Rotation inverse, Vector3 bodyPosition )
	{
		to.Clear();
		to.Radius = from.Radius;
		to.Shape = from.Shape;
		for ( int i = 0; i < from.Count; i++ ) to.Add( inverse * (q.Origin + V( from.Points[i] ) - bodyPosition) );
	}

	static unsafe bool ResolveTriangles( Query q, b3ShapeId id, float start, out float fraction, out Vector3 normal, out Vector3 point, out int triangle )
	{
		var end = q.Hit && (q.All is null || q.Sweep) ? MathF.Min( 1, q.Best.Fraction ) : 1;
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		for ( int i = 0; i < q.LocalCast.Count; i++ )
		{
			var a = V( q.LocalCast.Points[i] ) + q.LocalMotion * start;
			var b = V( q.LocalCast.Points[i] ) + q.LocalMotion * end;
			min = Vector3.Min( min, Vector3.Min( a, b ) );
			max = Vector3.Max( max, Vector3.Max( a, b ) );
		}

		var margin = q.LocalCast.Radius + 2 * LinearSlop;
		var bounds = new b3AABB { lowerBound = V( min - margin ), upperBound = V( max + margin ) };
		q.TriangleStart = start;
		q.TriangleHit = false;
		q.TriangleFraction = 1;
		if ( B3.b3Shape_GetType( id ) == b3ShapeType.b3_meshShape )
		{
			var mesh = B3.b3Shape_GetMesh( id );
			B3.b3QueryMesh( &mesh, bounds, &OnTraceTriangle, q.Context );
		}
		else
		{
			B3.b3QueryHeightField( B3.b3Shape_GetHeightField( id ), bounds, &OnTraceTriangle, q.Context );
		}

		q.ThrowIfFailed();
		fraction = q.TriangleFraction;
		normal = q.TriangleNormal;
		point = q.TrianglePoint;
		triangle = q.TriangleIndex;
		return q.TriangleHit;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe CBool OnTraceTriangle( b3Vec3 a, b3Vec3 b, b3Vec3 c, int index, void* context )
	{
		var q = Query.From( context );
		try
		{
			var corners = stackalloc b3Vec3[3];
			corners[0] = a;
			corners[1] = b;
			corners[2] = c;

			var face = Vector3.Cross( V( b ) - V( a ), V( c ) - V( a ) ).Normal;
			if ( Vector3.Dot( V( q.LocalCast.Points[0] ) - V( a ), face ) < 0 ) face = -face;

			var proxy = new b3ShapeProxy { points = corners, count = 3, radius = 0 };
			if ( Advance( q, proxy, null, 0, q.TriangleStart, face, out var fraction, out var normal, out var point )
				&& (!q.TriangleHit || fraction < q.TriangleFraction) )
			{
				q.TriangleHit = true;
				q.TriangleFraction = fraction;
				q.TriangleNormal = normal;
				q.TrianglePoint = point;
				q.TriangleIndex = index;
			}
			return true;
		}
		catch ( Exception e )
		{
			q.Failure ??= e;
			return false;
		}
	}

	// Native's DIST_EPSILON, which the player controller counts on
	const float Separation = 1f / 32;

	// The normal comes from the shrunk trace shape: between shapes this close the distance query's own is noise enough to tilt a wall
	static unsafe bool Advance( Query q, b3ShapeProxy shape, b3Plane* planes, int planeCount, float t, Vector3 touchNormal, out float fraction, out Vector3 normal, out Vector3 point )
	{
		fraction = 1;
		normal = default;
		point = default;

		var motion = q.LocalMotion;
		var length = motion.Length;
		fixed ( b3Vec3* cast = q.LocalCast.Points )
		{
			var input = new b3DistanceInput
			{
				proxyA = shape,
				proxyB = new b3ShapeProxy { points = cast, count = q.LocalCast.Count, radius = q.LocalCast.Radius },
				useRadii = true,
			};
			var cache = default( b3SimplexCache );
			var last = Vector3.Zero;
			const int Steps = 32;
			for ( int i = 0; i < Steps; i++ )
			{
				var offset = motion * t;
				input.transform = new b3Transform { p = V( offset ), q = new b3Quat { s = 1 } };
				var d = B3.b3ShapeDistance( &input, &cache, null, 0 );
				var n = d.distance > 0 ? V( d.normal ) : last;
				if ( d.distance < Separation * 1.25f || i == Steps - 1 )
				{
					var shrunk = TouchNormal( q, shape, offset );
					if ( !shrunk.IsNearZeroLength ) n = shrunk;
					else if ( !(d.distance > 1e-3f) && !touchNormal.IsNearZeroLength ) n = touchNormal;
					n = Polish( n, shape, planes, planeCount, touchNormal, q.LocalCast );
					point = V( d.pointA );
					if ( n.IsNearZeroLength )
					{
						fraction = t;
						normal = length > 0 ? -motion / length : default;
						return true;
					}

					if ( !(-Vector3.Dot( motion, n ) > 1e-4f * length) ) return false;
					fraction = t;
					normal = n;
					return true;
				}

				var approach = -Vector3.Dot( motion, n );
				if ( !(approach > 0) ) return false;
				t += (d.distance - Separation) / approach;
				if ( t > 1 ) return false;
				last = n;
			}

			return false;
		}
	}

	const float SnapCosine = 0.9995f;

	// Where a face meets something parallel the closest points are not unique, and Box3D's lie far enough apart to tilt the normal and stop a trace down a wall
	static unsafe Vector3 Polish( Vector3 n, b3ShapeProxy shape, b3Plane* planes, int planeCount, Vector3 face, Proxy trace )
	{
		if ( n.IsNearZeroLength ) return n;
		var best = n;
		var bestCosine = SnapCosine;
		for ( int i = 0; i < planeCount; i++ ) Snap( n, V( planes[i].normal ), ref best, ref bestCosine );
		Snap( n, face, ref best, ref bestCosine );
		if ( shape.count == 2 && shape.radius > 0 ) Snap( n, Square( n, V( shape.points[1] ) - V( shape.points[0] ) ), ref best, ref bestCosine );
		switch ( trace.Shape )
		{
			case ProxyShape.Box:
				{
					var origin = V( trace.Points[0] );
					Snap( n, V( trace.Points[1] ) - origin, ref best, ref bestCosine );
					Snap( n, V( trace.Points[2] ) - origin, ref best, ref bestCosine );
					Snap( n, V( trace.Points[4] ) - origin, ref best, ref bestCosine );
					break;
				}
			case ProxyShape.Capsule:
				Snap( n, Square( n, V( trace.Points[1] ) - V( trace.Points[0] ) ), ref best, ref bestCosine );
				break;
		}
		return best;
	}

	static Vector3 Square( Vector3 n, Vector3 axis )
	{
		var lengthSquared = axis.LengthSquared;
		return lengthSquared > 1e-8f ? n - axis * (Vector3.Dot( n, axis ) / lengthSquared) : default;
	}

	static void Snap( Vector3 n, Vector3 candidate, ref Vector3 best, ref float bestCosine )
	{
		var length = candidate.Length;
		if ( !(length > 1e-6f) ) return;
		candidate /= length;
		var cosine = Vector3.Dot( n, candidate );
		if ( cosine < 0 )
		{
			candidate = -candidate;
			cosine = -cosine;
		}
		if ( cosine > bestCosine )
		{
			best = candidate;
			bestCosine = cosine;
		}
	}

	static unsafe Vector3 TouchNormal( Query q, b3ShapeProxy shape, Vector3 offset )
	{
		if ( q.LocalSolid.Count == 0 ) return default;
		fixed ( b3Vec3* solid = q.LocalSolid.Points )
		{
			var input = new b3DistanceInput
			{
				proxyA = shape,
				proxyB = new b3ShapeProxy { points = solid, count = q.LocalSolid.Count, radius = q.LocalSolid.Radius },
				transform = new b3Transform { p = V( offset ), q = new b3Quat { s = 1 } },
				useRadii = true,
			};
			var cache = default( b3SimplexCache );
			var d = B3.b3ShapeDistance( &input, &cache, null, 0 );
			return d.distance > 0 ? V( d.normal ) : default;
		}
	}

	void SweepBody( Query q, PhysicsBody self )
	{
		var frame = new Transform( q.Request.StartPos, q.Request.StartShape.StartRot );
		foreach ( var shape in self.Shapes )
		{
			if ( shape.Kind is ShapeKind.Mesh or ShapeKind.HeightField ) continue;
			q.SweepShape = shape;
			q.SweepFrame = frame;
			CastShape( q );
			q.Solid.Clear();
			if ( q.Hit && q.Best.StartedInSolid != 0 ) return;
		}
	}

	static bool BodyShapeProxy( Proxy q, PhysicsShape shape, Transform frame, float shrink )
	{
		q.Clear();
		var rotation = frame.Rotation;
		switch ( shape.Kind )
		{
			case ShapeKind.Sphere:
				q.Add( rotation * shape.Center );
				q.Radius = MathF.Max( shape.Radius - shrink, 0.001f );
				return true;
			case ShapeKind.Capsule:
				q.Add( rotation * shape.PointA );
				q.Add( rotation * shape.PointB );
				q.Radius = MathF.Max( shape.Radius - shrink, 0.001f );
				q.Shape = ProxyShape.Capsule;
				return true;
			case ShapeKind.Box:
				{
					var half = Vector3.Max( shape.Extents - shrink, 0.001f );
					q.Shape = ProxyShape.Box;
					for ( int i = 0; i < 8; i++ )
					{
						var corner = new Vector3( (i & 1) != 0 ? half.x : -half.x, (i & 2) != 0 ? half.y : -half.y, (i & 4) != 0 ? half.z : -half.z );
						q.Add( rotation * shape.Local.PointToWorld( corner ) );
					}
					return true;
				}
			case ShapeKind.Hull when shape.Hull is { IsValid: true } hull:
				{
					// At most Box3D's 64 points: a larger hull is cast as an even sample of its vertices
					var vertices = hull.Vertices;
					var step = Math.Max( 1, (vertices.Length + MaxProxyPoints - 1) / MaxProxyPoints );
					var centre = Vector3.Zero;
					foreach ( var v in vertices ) centre += v;
					centre /= vertices.Length;
					for ( int i = 0; i < vertices.Length && q.Count < MaxProxyPoints; i += step )
					{
						var v = vertices[i];
						if ( shrink > 0 )
						{
							var d = v - centre;
							var length = d.Length;
							if ( length > 1e-5f ) v = centre + d * MathF.Max( 0, 1 - shrink / length );
						}
						q.Add( rotation * shape.Local.PointToWorld( v ) );
					}
					return q.Count > 0;
				}
		}

		return false;
	}

	// s&box's trace filters, in native's order
	static unsafe bool Passes( PhysicsShape shape, in Request request, IntPtr ignoreBody )
	{
		if ( shape.IgnoreTraces ) return false;
		var body = shape.Body;
		if ( body is null || body.Removed || !body.Enabled ) return false;
		if ( ignoreBody != IntPtr.Zero && body.handle == ignoreBody ) return false;

		// Areas also hold shapes that are neither solid nor triggers: those trace like solid ones
		var trigger = shape.Trigger;
		switch ( request.TriggerFilter )
		{
			case 0 when trigger: return false;
			case 2 when !trigger: return false;
		}

		var set = request.ObjectSetMask;
		if ( set != 0 )
		{
			if ( (set & 1) != 0 && body.Type == PhysicsBodyType.Static ) return false;
			if ( (set & 2) != 0 && body.Type == PhysicsBodyType.Dynamic ) return false;
			if ( (set & 4) != 0 && body.Type == PhysicsBodyType.Keyframed ) return false;
		}

		var tags = shape.Tags.All;
		fixed ( uint* exclude = request.TagExclude, require = request.TagRequire, any = request.TagAny )
		{
			for ( int i = 0; i < Request.NumTagFields && exclude[i] != 0; i++ )
				if ( tags.IndexOf( exclude[i] ) >= 0 ) return false;

			for ( int i = 0; i < Request.NumTagFields && require[i] != 0; i++ )
				if ( tags.IndexOf( require[i] ) < 0 ) return false;

			if ( any[0] != 0 )
			{
				var matched = false;
				for ( int i = 0; i < Request.NumTagFields && any[i] != 0 && !matched; i++ )
					matched = tags.IndexOf( any[i] ) >= 0;
				if ( !matched ) return false;
			}
		}

		if ( request.FilterDelegate != IntPtr.Zero )
		{
			var accept = ((delegate* unmanaged< int, byte >)request.FilterDelegate)( shape.ManagedHandle );
			if ( accept == 0 ) return false;
		}

		return true;
	}

	static unsafe void Fill( ref Result result, in Request request, PhysicsShape shape, float fraction, Vector3 hitPosition, Vector3 normal, bool startSolid, int triangle, int surface = -1 )
	{
		if ( triangle >= 0 && shape.Kind == ShapeKind.Mesh ) triangle = shape.LiveMesh?.OriginalTriangle( triangle ) ?? -1;

		result.StartPos = request.StartPos;
		result.EndPos = Vector3.Lerp( request.StartPos, request.EndPos, fraction );
		result.HitPos = hitPosition;
		result.Normal = normal;
		result.Fraction = fraction;
		result.StartedInSolid = startSolid ? (byte)1 : (byte)0;
		result.PhysicsBodyHandle = shape.Body.ManagedHandle;
		result.PhysicsShapeHandle = shape.ManagedHandle;
		result.TriangleIndex = triangle;
		result.SurfaceProperty = surface >= 0 ? surface : triangle >= 0 && shape.Kind == ShapeKind.Mesh ? shape.SurfaceOfTriangle( triangle ) : SurfaceAt( shape, hitPosition );

		var tags = shape.Tags.All;
		fixed ( uint* t = result.Tags )
		{
			for ( int i = 0; i < Result.NumTagFields; i++ ) t[i] = i < tags.Length ? tags[i] : 0;
		}
	}
}

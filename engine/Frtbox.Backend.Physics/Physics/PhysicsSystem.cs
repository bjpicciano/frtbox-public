namespace Frtbox.Backend.Physics;

internal sealed class PhysicsSystem : Ig_pPhysicsSystemStatic
{
	static readonly object sync = new();
	static readonly List<PhysicsWorld> worlds = [];

	internal static void Register( PhysicsWorld world )
	{
		lock ( sync ) worlds.Add( world );
	}

	internal static void Unregister( PhysicsWorld world )
	{
		lock ( sync ) worlds.Remove( world );
	}

	internal static PhysicsWorld[] Worlds
	{
		get { lock ( sync ) return [.. worlds]; }
	}

	int Ig_pPhysicsSystemStatic.NumWorlds()
	{
		lock ( sync ) return worlds.Count;
	}

	// Every world steps on the engine's physics workers, whatever useThreadPool asks
	IIPhysicsWorld Ig_pPhysicsSystemStatic.CreateWorldWithThreading( bool useThreadPool )
	{
		return new PhysicsWorld();
	}

	void Ig_pPhysicsSystemStatic.DestroyWorld( IIPhysicsWorld world )
	{
		if ( world is PhysicsWorld w ) w.Free();
	}

	IIPhysSurfacePropertyController Ig_pPhysicsSystemStatic.GetSurfacePropertyController() => SurfacePropertyController.Instance;

	unsafe bool Ig_pPhysicsSystemStatic.CastHeightField( out Vector3 vOut, out Vector3 vNormalOut, out float flFraction, Vector3 vRayStart, Vector3 vRayDelta, IntPtr Heights, int SizeX, int SizeY, float SizeScale, float HeightScale )
	{
		vOut = default;
		vNormalOut = default;
		flFraction = 1;
		if ( Heights == IntPtr.Zero || SizeX < 2 || SizeY < 2 ) return false;

		// The terrain places the shape with Rotation.From( 0, 90, 90 ) and its casts with Rotation.From( 0, 0, 90 ): the cast's frame is the shape's turned a quarter about the height axis
		static Vector3 ToShape( Vector3 v ) => new( -v.z, v.y, v.x );
		// Despite its name the second vector is where the ray ends: upstream's terrain passes Ray.ProjectSafe( distance )
		var delta = vRayDelta - vRayStart;
		var field = new HeightFieldData( (ushort*)Heights, null, SizeX, SizeY, SizeScale, HeightScale );
		if ( !field.Raycast( ToShape( vRayStart ), ToShape( delta ), out var fraction, out var normal, out _, out _ ) ) return false;

		flFraction = fraction;
		vOut = vRayStart + delta * fraction;
		vNormalOut = new Vector3( normal.z, normal.y, -normal.x );
		return true;
	}

	void Ig_pPhysicsSystemStatic.UpdateSurfaceProperties( ICPhysSurfaceProperties pSurfaceProperties )
	{
		if ( pSurfaceProperties is not SurfaceProperties surface ) return;
		foreach ( var world in Worlds )
			foreach ( var body in world.BodiesSnapshot() )
			{
				foreach ( var shape in body.Shapes )
				{
					if ( shape.SurfaceIndex != surface.Index ) continue;
					body.MassChanged();
					body.Change( BodyChange.Surfaces );
					break;
				}
			}
	}
}

internal sealed class PhysicsTraceProvider : IPhysicsTraceStatic
{
	PhysicsTrace.Result IPhysicsTraceStatic.Trace( PhysicsTrace.Request request )
	{
		var world = Handles.Get<PhysicsWorld>( request.World.self );
		if ( world is null )
		{
			return new PhysicsTrace.Result { StartPos = request.StartPos, EndPos = request.EndPos, HitPos = request.EndPos, Fraction = 1, TriangleIndex = -1 };
		}

		return world.Trace( request );
	}

	void IPhysicsTraceStatic.TraceAll( PhysicsTrace.Request request, ICUtlVectorTraceResult results )
	{
		if ( results is not TraceResultVector vector ) return;
		Handles.Get<PhysicsWorld>( request.World.self )?.TraceAll( request, vector.Items );
	}

	PhysicsTrace.Result IPhysicsTraceStatic.TraceAgainstCapsule( PhysicsTrace.Request request, Capsule capsule, Transform tx )
		=> PrimitiveTrace.Capsule( request, capsule, tx );

	PhysicsTrace.Result IPhysicsTraceStatic.TraceAgainstBBox( PhysicsTrace.Request request, BBox box, Transform tx )
		=> PrimitiveTrace.Box( request, box, tx );

	PhysicsTrace.Result IPhysicsTraceStatic.TraceAgainstSphere( PhysicsTrace.Request request, Sphere sphere, Transform tx )
		=> PrimitiveTrace.Capsule( request, new Capsule( sphere.Center, sphere.Center, sphere.Radius ), tx );
}

internal sealed class TraceResultVector( int capacity ) : NativeObject, ICUtlVectorTraceResult
{
	internal readonly List<PhysicsTrace.Result> Items = new( Math.Max( capacity, 0 ) );

	void ICUtlVectorTraceResult.DeleteThis() { }
	int ICUtlVectorTraceResult.Count() => Items.Count;
	PhysicsTrace.Result ICUtlVectorTraceResult.Element( int i ) => (uint)i < (uint)Items.Count ? Items[i] : default;
	void ICUtlVectorTraceResult.RemoveAll() => Items.Clear();

	sealed class Factory : ICUtlVectorTraceResultStatic
	{
		ICUtlVectorTraceResult ICUtlVectorTraceResultStatic.Create( int growsize, int initialcapacity ) => new TraceResultVector( initialcapacity );
	}
}

internal sealed class QueryResult : NativeObject, ICQueryResult
{
	internal readonly List<PhysicsShape> Shapes = [];

	void ICQueryResult.DeleteThis() { }
	int ICQueryResult.Count() => Shapes.Count;
	IIPhysicsShape ICQueryResult.Element( int i ) => (uint)i < (uint)Shapes.Count ? Shapes[i] : null;
	IIPhysicsBody ICQueryResult.BodyAt( int i ) => (uint)i < (uint)Shapes.Count ? Shapes[i].Body : null;
	void ICQueryResult.RemoveAll() => Shapes.Clear();

	sealed class Factory : ICQueryResultStatic
	{
		ICQueryResult ICQueryResultStatic.Create() => new QueryResult();
	}
}

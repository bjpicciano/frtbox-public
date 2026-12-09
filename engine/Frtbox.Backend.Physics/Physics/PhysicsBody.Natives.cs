namespace Frtbox.Backend.Physics;

partial class PhysicsBody
{
	internal unsafe void ApplyCreationSettings( in PhysicsBodySettings s )
	{
		Type = s.BodyType;
		Position = s.Position;
		Rotation = s.Rotation;
		LinearVelocity = s.Velocity;
		AngularVelocity = s.AngularVelocity;
		LinearDamping = s.LinearDamping;
		AngularDamping = s.AngularDamping;
		GravityScale = s.GravityScale;
		SleepThreshold = s.SleepThreshold;
		MassOverride = s.Mass > 0 ? s.Mass : 0;
		InertiaScale = s.InertiaScale > 0 ? s.InertiaScale : 1;
		MassCenterOverride = s.MassCenter;
		GravityEnabled = (s.Flags & PhysicsBodyCreationFlags.Gravity) != 0;
		AutoSleep = (s.Flags & PhysicsBodyCreationFlags.AutoSleep) != 0;
		Sleeping = (s.Flags & PhysicsBodyCreationFlags.Awake) == 0;
		Bullet = (s.Flags & PhysicsBodyCreationFlags.Bullet) != 0;
		OverrideMassCenter = (s.Flags & PhysicsBodyCreationFlags.OverrideMassCenter) != 0;
		var locks = s.MotionLocks;
		LockX = (locks & 1) != 0;
		LockY = (locks & 2) != 0;
		LockZ = (locks & 4) != 0;
		LockPitch = (locks & 8) != 0;
		LockYaw = (locks & 16) != 0;
		LockRoll = (locks & 32) != 0;
	}

	IIPhysicsWorld IIPhysicsBody.GetWorld() => World;

	void IIPhysicsBody.SetGravityScale( float f )
	{
		GravityScale = f;
		Change( BodyChange.Damping );
	}

	float IIPhysicsBody.GetGravityScale() => GravityScale;
	bool IIPhysicsBody.IsGravityEnabled() => GravityEnabled;

	void IIPhysicsBody.EnableGravity( bool value )
	{
		if ( GravityEnabled == value ) return;
		GravityEnabled = value;
		Change( BodyChange.Damping );
	}

	void IIPhysicsBody.SetMass( float f )
	{
		MassOverride = f > 0 && float.IsFinite( f ) ? f : 0;
		Change( BodyChange.Mass );
	}

	float IIPhysicsBody.GetMass() => Mass;

	Vector3 IIPhysicsBody.GetMassCenter() => WorldMassCenter;
	Vector3 IIPhysicsBody.GetLocalMassCenter() => LocalMassCenter;

	void IIPhysicsBody.SetLocalMassCenter( Vector3 v )
	{
		MassCenterOverride = v;
		if ( OverrideMassCenter ) Change( BodyChange.Mass );
	}

	void IIPhysicsBody.SetOverrideMassCenter( bool bOverride )
	{
		if ( OverrideMassCenter == bOverride ) return;
		OverrideMassCenter = bOverride;
		Change( BodyChange.Mass );
	}

	bool IIPhysicsBody.GetOverrideMassCenter() => OverrideMassCenter;

	void IIPhysicsBody.SetPosition( Vector3 v ) => Teleport( v, Rotation );
	Vector3 IIPhysicsBody.GetPosition() => Position;
	void IIPhysicsBody.SetOrientation( Rotation q ) => Teleport( Position, q );
	Rotation IIPhysicsBody.GetOrientation() => Rotation;
	void IIPhysicsBody.SetTransform( Vector3 v, Rotation q ) => Teleport( v, q );
	Transform IIPhysicsBody.GetTransform() => Transform;

	void Teleport( Vector3 position, Rotation rotation )
	{
		if ( !Finite( position ) || !float.IsFinite( rotation.w ) ) return;
		if ( Type != PhysicsBodyType.Static ) WakeForChange();
		SetState( BodyChange.Transform, position: position, rotation: rotation.Normal );
	}

	void IIPhysicsBody.SetLinearVelocity( Vector3 v )
	{
		if ( !Finite( v ) ) return;
		if ( v.LengthSquared > 0 ) WakeForChange();
		SetState( BodyChange.Velocity, linear: IsDynamic ? LockLinear( v ) : v );
	}

	Vector3 IIPhysicsBody.GetLinearVelocity() => LinearVelocity;
	Vector3 IIPhysicsBody.GetVelocityAtPoint( Vector3 v ) => VelocityAt( v );

	void IIPhysicsBody.AddLinearVelocity( Vector3 v )
	{
		if ( !Finite( v ) ) return;
		WakeForChange();
		SetState( BodyChange.Velocity, linear: LinearVelocity + (IsDynamic ? LockLinear( v ) : v) );
	}

	void IIPhysicsBody.SetAngularVelocity( Vector3 v )
	{
		if ( !Finite( v ) ) return;
		if ( v.LengthSquared > 0 ) WakeForChange();
		SetState( BodyChange.Velocity, angular: IsDynamic ? LockAngular( v ) : v );
	}

	Vector3 IIPhysicsBody.GetAngularVelocity() => AngularVelocity;

	void IIPhysicsBody.Wake() => WakeForChange();

	void IIPhysicsBody.Sleep()
	{
		if ( Sleeping || Type == PhysicsBodyType.Static ) return;
		SetState( BodyChange.Sleep | BodyChange.Velocity, linear: default( Vector3 ), angular: default( Vector3 ), sleeping: true );
	}

	bool IIPhysicsBody.IsSleeping() => Sleeping;

	void IIPhysicsBody.EnableAutoSleeping()
	{
		AutoSleep = true;
		Change( BodyChange.Sleep );
	}

	void IIPhysicsBody.DisableAutoSleeping()
	{
		AutoSleep = false;
		WakeForChange();
		Change( BodyChange.Sleep );
	}

	void IIPhysicsBody.SetSleepThreshold( float threshold )
	{
		SleepThreshold = threshold;
		Change( BodyChange.Sleep );
	}
	float IIPhysicsBody.GetSleepThreshold() => SleepThreshold;

	void IIPhysicsBody.EnableTouchEvents()
	{
		foreach ( var shape in Shapes ) shape.FunctionMask |= (byte)CollisionFunction.TouchEvent;
		Change( BodyChange.Shapes );
	}

	void IIPhysicsBody.DisableTouchEvents()
	{
		foreach ( var shape in Shapes ) shape.FunctionMask = (byte)(shape.FunctionMask & ~(byte)CollisionFunction.TouchEvent);
		Change( BodyChange.Shapes );
	}

	bool IIPhysicsBody.IsTouchEventEnabled()
	{
		foreach ( var shape in Shapes ) if ( shape.HasTouchEvents ) return true;
		return false;
	}

	PhysicsBodyType IIPhysicsBody.GetType_Native() => Type;

	void IIPhysicsBody.SetType( PhysicsBodyType type )
	{
		if ( Type == type ) return;
		Type = type;
		const BodyChange changed = BodyChange.Mode | BodyChange.Mass | BodyChange.Velocity | BodyChange.Sleep;
		if ( type == PhysicsBodyType.Dynamic ) Change( changed );
		else if ( type == PhysicsBodyType.Static ) SetState( changed, linear: default( Vector3 ), angular: default( Vector3 ), sleeping: false );
		else SetState( changed, sleeping: false );
	}

	int IIPhysicsBody.GetShapeCount() => Shapes.Count;

	IIPhysicsShape IIPhysicsBody.GetShape( int nShape ) => (uint)nShape < (uint)Shapes.Count ? Shapes[nShape] : null;

	IIPhysicsShape IIPhysicsBody.AddSphereShape( Vector3 vCenter, float flRadius, PhysicsShapeSettings settings )
	{
		var shape = new PhysicsShape( this, ShapeKind.Sphere ) { Center = vCenter, Radius = MathF.Max( flRadius, 0.001f ) };
		return AddShape( shape, settings );
	}

	IIPhysicsShape IIPhysicsBody.AddCapsuleShape( Vector3 vCenter1, Vector3 vCenter2, float flRadius, PhysicsShapeSettings settings )
	{
		var shape = new PhysicsShape( this, ShapeKind.Capsule ) { PointA = vCenter1, PointB = vCenter2, Radius = MathF.Max( flRadius, 0.001f ) };
		return AddShape( shape, settings );
	}

	IIPhysicsShape IIPhysicsBody.AddBoxShape( Vector3 position, Rotation rotation, Vector3 extent, PhysicsShapeSettings settings )
	{
		var shape = new PhysicsShape( this, ShapeKind.Box ) { Local = new Transform( position, rotation.Normal ), Extents = Vector3.Max( extent.Abs(), 0.001f ) };
		return AddShape( shape, settings );
	}

	unsafe IIPhysicsShape IIPhysicsBody.AddHullShape( Vector3 position, Rotation rotation, int numVertices, IntPtr vertices, PhysicsShapeSettings settings )
	{
		var points = numVertices > 0 && vertices != IntPtr.Zero ? new ReadOnlySpan<Vector3>( (void*)vertices, numVertices ) : default;
		return AddHull( points, new Transform( position, rotation.Normal ), settings, null );
	}

	// 256 half-edges is the most native's 8-bit indices address; managed code reports a sphere as a failed hull
	internal PhysicsShape AddHull( ReadOnlySpan<Vector3> points, Transform local, in PhysicsShapeSettings settings, object source )
	{
		var shared = SharedHull.For( source, points );
		var hull = shared.Managed;
		var halfEdges = hull.IsValid ? hull.HalfEdgeCount() : 0;
		if ( hull.IsValid && halfEdges <= ConvexHull.MaxHalfEdges )
			return AddShape( new PhysicsShape( this, ShapeKind.Hull ) { Local = local, Hull = hull, SharedHull = shared }, settings );

		return AddBoundingSphere( points, local, settings, hull.IsValid ? $"hull of {hull.Vertices.Length} vertices, {halfEdges} half-edges" : $"hull of {points.Length} points with no volume" );
	}

	// Never null, as native's: callers go on adding shapes, and managed code warns when it gets a sphere back
	PhysicsShape AddBoundingSphere( ReadOnlySpan<Vector3> points, Transform local, in PhysicsShapeSettings settings, string reason )
	{
		PhysicsStats.SphereFallback( reason );
		var bounds = points.IsEmpty ? default : BBox.FromPoints( points.ToArray() );
		float radius = 0.001f;
		foreach ( var p in points ) radius = MathF.Max( radius, (p - bounds.Center).Length );
		return AddShape( new PhysicsShape( this, ShapeKind.Sphere ) { Center = local.PointToWorld( bounds.Center ), Radius = radius }, settings );
	}

	IIPhysicsShape IIPhysicsBody.AddHullShape( IRnHull_t hull, Transform xform, PhysicsShapeSettings settings )
		=> AddHull( hull is IHullSource h ? h.Points : default, xform, settings, hull as IHullSource );

	IIPhysicsShape IIPhysicsBody.AddHullShape( IRnMesh_t mesh, Transform xform, PhysicsShapeSettings settings )
		=> AddHull( mesh is IMeshSource m ? m.Vertices : default, xform, settings, mesh as IMeshSource );

	unsafe IIPhysicsShape IIPhysicsBody.AddMeshShape( int numVertices, IntPtr vertices, int numIndices, IntPtr indices, int nMaterialCount, PhysicsShapeSettings settings )
	{
		if ( vertices == IntPtr.Zero || indices == IntPtr.Zero || numVertices <= 0 || numIndices < 3 )
			return AddBoundingSphere( vertices == IntPtr.Zero || numVertices <= 0 ? default : new ReadOnlySpan<Vector3>( (void*)vertices, numVertices ), global::Transform.Zero, settings, "empty mesh" );
		var shape = new PhysicsShape( this, ShapeKind.Mesh )
		{
			Vertices = new ReadOnlySpan<Vector3>( (void*)vertices, numVertices ).ToArray(),
			Indices = new ReadOnlySpan<int>( (void*)indices, numIndices - numIndices % 3 ).ToArray(),
		};
		return AddShape( shape, settings );
	}

	IIPhysicsShape IIPhysicsBody.AddMeshShape( IRnMesh_t mesh, Transform xform, int nMaterialCount, PhysicsShapeSettings settings )
	{
		if ( mesh is not IMeshSource m || m.Vertices.Length == 0 || m.Triangles.Length < 3 )
			return AddBoundingSphere( mesh is IMeshSource source ? source.Vertices : default, xform, settings, "empty mesh" );
		var (vertices, indices) = MeshPlacements.For( m, xform, m.Vertices, m.Triangles );
		var shape = new PhysicsShape( this, ShapeKind.Mesh )
		{
			Vertices = vertices,
			Indices = indices,
			TriangleMaterials = m.Materials.IsEmpty ? null : m.Materials.ToArray(),
			Mesh = SharedMesh.For( m, xform, m.Vertices, m.Triangles, m.Materials ),
		};
		return AddShape( shape, settings );
	}

	unsafe IIPhysicsShape IIPhysicsBody.AddHeightFieldShape( IntPtr pHeights, IntPtr pMaterials, int sizeX, int sizeY, float sizeScale, float heightScale, int nMaterialCount, PhysicsShapeSettings settings )
	{
		if ( pHeights == IntPtr.Zero || sizeX < 2 || sizeY < 2 ) return AddBoundingSphere( default, global::Transform.Zero, settings, "empty height field" );
		var data = new HeightFieldData( (ushort*)pHeights, (byte*)pMaterials, sizeX, sizeY, sizeScale, heightScale );
		var shape = new PhysicsShape( this, ShapeKind.HeightField ) { HeightField = data };
		return AddShape( shape, settings );
	}

	void IIPhysicsBody.RemoveShape( IIPhysicsShape pShape )
	{
		if ( pShape is PhysicsShape shape && shape.Body == this ) RemoveShape( shape, true );
	}

	void IIPhysicsBody.PurgeShapes()
	{
		var all = Shapes.ToArray();
		foreach ( var shape in all ) RemoveShape( shape, true );
	}

	void IIPhysicsBody.ApplyLinearImpulse( Vector3 impulse )
	{
		if ( Finite( impulse ) ) Impulse( impulse, null );
	}

	void IIPhysicsBody.ApplyLinearImpulseAtWorldSpace( Vector3 impulse, Vector3 pos )
	{
		if ( Finite( impulse ) && Finite( pos ) ) Impulse( impulse, pos );
	}

	void IIPhysicsBody.ApplyAngularImpulse( Vector3 impulse )
	{
		if ( Finite( impulse ) ) AngularImpulse( impulse );
	}

	void IIPhysicsBody.ApplyForce( Vector3 F )
	{
		if ( !IsDynamic || !Finite( F ) ) return;
		PendingForce += F;
		WakeForChange();
		World?.MarkForced( this );
	}

	void IIPhysicsBody.ApplyForceAt( Vector3 F, Vector3 r )
	{
		if ( !IsDynamic || !Finite( F ) || !Finite( r ) ) return;
		PendingForce += F;
		PendingTorque += Vector3.Cross( r - WorldMassCenter, F );
		WakeForChange();
		World?.MarkForced( this );
	}

	void IIPhysicsBody.ApplyTorque( Vector3 M )
	{
		if ( !IsDynamic || !Finite( M ) ) return;
		PendingTorque += M;
		WakeForChange();
		World?.MarkForced( this );
	}

	void IIPhysicsBody.ClearForces() => PendingForce = default;
	void IIPhysicsBody.ClearTorque() => PendingTorque = default;

	void IIPhysicsBody.Enable()
	{
		if ( Enabled ) return;
		Enabled = true;
		Change( BodyChange.Space | BodyChange.Transform | BodyChange.Velocity );
	}

	void IIPhysicsBody.Disable()
	{
		if ( !Enabled ) return;
		Enabled = false;
		Change( BodyChange.Space );
	}

	bool IIPhysicsBody.IsEnabled() => Enabled;

	void IIPhysicsBody.BuildMass() => MassChanged();

	bool IIPhysicsBody.SetMassUpdatesDeferred( bool defer )
	{
		var was = massDeferred;
		massDeferred = defer;
		if ( was && !defer ) MassChanged();
		return was;
	}

	void IIPhysicsBody.SetLinearDamping( float d )
	{
		LinearDamping = MathF.Max( 0, d );
		Change( BodyChange.Damping );
	}

	float IIPhysicsBody.GetLinearDamping() => LinearDamping;

	void IIPhysicsBody.SetAngularDamping( float d )
	{
		AngularDamping = MathF.Max( 0, d );
		Change( BodyChange.Damping );
	}

	float IIPhysicsBody.GetAngularDamping() => AngularDamping;

	BBox IIPhysicsBody.BuildBounds() => Bounds().Grow( PhysicsWorld.SpeculativeDistance );

	float IIPhysicsBody.GetDensity()
	{
		float sum = 0;
		int count = 0;
		foreach ( var shape in Shapes )
		{
			sum += shape.Surface?.Density ?? 0;
			count++;
		}

		return count > 0 ? sum / count : 0;
	}

	Vector3 IIPhysicsBody.GetClosestPoint( Vector3 vPoint ) => ClosestPoint.OnBody( this, vPoint );

	void IIPhysicsBody.SetMaterialIndex( StringToken name )
	{
		var index = SurfacePropertyController.Instance.Find( name.Value )?.Index ?? 0;
		foreach ( var shape in Shapes ) shape.SurfaceIndex = index;
		MassChanged();
		Change( BodyChange.Shapes );
	}

	IIPhysAggregateInstance IIPhysicsBody.GetAggregate() => Aggregate;

	void IIPhysicsBody.SetTargetTransform( Vector3 vTargetPosition, Rotation vTargetAngles, float flTimeOffset )
	{
		if ( !Finite( vTargetPosition ) ) return;
		if ( Type != PhysicsBodyType.Keyframed || flTimeOffset <= 0 )
		{
			Teleport( vTargetPosition, vTargetAngles );
			return;
		}

		// As Box2D's kinematic target; Box3D moves the mass centre by the linear velocity, so that is what is aimed at the target
		var target = vTargetAngles.Normal;
		var center = LocalMassCenter;
		var linear = (vTargetPosition + target * center - (Position + Rotation * center)) / flTimeOffset;
		var angular = AngularVelocityOf( target * Rotation.Inverse, flTimeOffset );
		// Any real move wakes it: upstream stops moving a keyframed collider whose body sleeps
		if ( !vTargetPosition.AlmostEqual( Position, 1e-4f ) || angular.Length * flTimeOffset > 1e-5f ) WakeForChange();
		SetState( BodyChange.Velocity, linear: linear, angular: angular );
	}

	internal static Vector3 AngularVelocityOf( Rotation delta, float time )
	{
		var q = delta._quat;
		if ( q.W < 0 ) q = -q;
		var sinHalf = MathF.Sqrt( q.X * q.X + q.Y * q.Y + q.Z * q.Z );
		if ( sinHalf < 1e-7f || time <= 0 ) return default;
		var angle = 2 * MathF.Atan2( sinHalf, q.W );
		return new Vector3( q.X, q.Y, q.Z ) / sinHalf * (angle / time);
	}

	bool IIPhysicsBody.CheckOverlap( IIPhysicsBody body, Transform transform )
		=> body is PhysicsBody other && World is { } world && world.Overlaps( this, other, transform );

	bool IIPhysicsBody.ComputePenetration( IIPhysicsBody body, Transform transform, out Vector3 direction, out float distance )
	{
		direction = default;
		distance = 0;
		return body is PhysicsBody other && World is { } world && world.Penetration( this, other, transform, out direction, out distance );
	}

	int IIPhysicsBody.GetScrapeContacts( IntPtr buffer, int maxCount ) => World?.ScrapeContacts( this, buffer, maxCount ) ?? 0;

	Vector3 IIPhysicsBody.GetLocalInertiaVector() => Inertia.Moments;
	Rotation IIPhysicsBody.GetLocalInertiaOrientation() => Inertia.Axes;

	void IIPhysicsBody.SetLocalInertia( Vector3 vInertia, Rotation qRotation )
	{
		InertiaOverride = true;
		InertiaOverrideMoments = vInertia.Abs();
		InertiaOverrideAxes = qRotation.Normal;
		Change( BodyChange.Mass );
	}

	void IIPhysicsBody.ResetLocalInertia()
	{
		InertiaOverride = false;
		Change( BodyChange.Mass );
	}

	void IIPhysicsBody.ScaleInertia( float scale )
	{
		if ( !(scale > 0) || !float.IsFinite( scale ) ) return;
		InertiaScale = scale;
		Change( BodyChange.Mass );
	}

	IIPhysicsBody IIPhysicsBody.ManagedObject() => this;

	void IIPhysicsBody.SetMotionLocks( bool x, bool y, bool z, bool pitch, bool yaw, bool roll )
	{
		LockX = x;
		LockY = y;
		LockZ = z;
		LockPitch = pitch;
		LockYaw = yaw;
		LockRoll = roll;
		SetState( BodyChange.Locks | BodyChange.Velocity, linear: LockLinear( LinearVelocity ), angular: LockAngular( AngularVelocity ) );
	}

	bool IIPhysicsBody.IsTouching( IIPhysicsBody pBody, bool bTriggers ) => pBody is PhysicsBody other && World is { } world && world.IsTouching( this, other, bTriggers );

	bool IIPhysicsBody.IsTouching( IIPhysicsShape pShape, bool bTriggers ) => pShape is PhysicsShape other && World is { } world && world.IsTouching( this, other, bTriggers );

	void IIPhysicsBody.ResetProxy() => Change( BodyChange.Filter );

	void IIPhysicsBody.SetBullet( bool bEnabled )
	{
		if ( Bullet == bEnabled ) return;
		Bullet = bEnabled;
		Change( BodyChange.Ccd );
	}

	void IIPhysicsBody.ApplyBuoyancyImpulse( Vector3 planeOrigin, Vector3 planeNormal, float fluidDensity, float linearDrag, float angularDrag, Vector3 fluidVelocity, Vector3 gravity, float dt )
		=> Buoyancy.Apply( this, planeOrigin, planeNormal, fluidDensity, linearDrag, angularDrag, fluidVelocity, gravity, dt );

	void IIPhysicsBody.SetContactRecycling( bool bEnabled ) => ContactRecycling = bEnabled;
}

using Frtbox.Box3D;
using static Frtbox.Backend.Physics.Box3DRuntime;

namespace Frtbox.Backend.Physics;

partial class PhysicsBody
{
	internal b3BodyId B3Body;
	internal bool B3Created;
	int b3Slot;

	static b3BodyType TypeOf( PhysicsBodyType type ) => type switch
	{
		PhysicsBodyType.Dynamic => b3BodyType.b3_dynamicBody,
		PhysicsBodyType.Keyframed => b3BodyType.b3_kinematicBody,
		_ => b3BodyType.b3_staticBody,
	};

	// Box3D zeroes locked velocities only after contacts are solved, so gravity on a locked support would carry what rests on it down with it
	float BoxGravityScale => GravityEnabled && !(LockX && LockY && LockZ) ? GravityScale : 0;

	b3MotionLocks Locks => new()
	{
		linearX = LockX,
		linearY = LockY,
		linearZ = LockZ,
		angularX = LockRoll,
		angularY = LockPitch,
		angularZ = LockYaw,
	};

	internal unsafe void Sync( PhysicsWorld world )
	{
		var changes = TakeChanges();

		if ( !B3Created )
		{
			var def = B3.b3DefaultBodyDef();
			def.type = TypeOf( Type );
			def.position = V( Position );
			def.rotation = Q( Rotation );
			if ( Type != PhysicsBodyType.Static )
			{
				def.linearVelocity = V( LinearVelocity );
				def.angularVelocity = V( AngularVelocity );
			}
			def.linearDamping = LinearDamping;
			def.angularDamping = AngularDamping;
			def.gravityScale = BoxGravityScale;
			def.sleepThreshold = SleepThreshold;
			def.enableSleep = AutoSleep;
			def.isAwake = !Sleeping || Type == PhysicsBodyType.Static;
			def.isBullet = Bullet;
			def.isEnabled = Enabled;
			def.motionLocks = Locks;
			def.enableContactRecycling = ContactRecycling;
			b3Slot = world.TakeSlot( this );
			def.userData = (void*)(nint)b3Slot;
			B3Body = B3.b3CreateBody( world.Id, &def );
			B3Created = true;
			changes = BodyChange.Shapes | BodyChange.Mass;
		}
		else
		{
			var id = B3Body;
			if ( (changes & BodyChange.Mode) != 0 )
			{
				B3.b3Body_SetType( id, TypeOf( Type ) );
				changes |= BodyChange.Mass | BodyChange.Velocity | BodyChange.Sleep;
			}

			if ( (changes & BodyChange.Transform) != 0 ) B3.b3Body_SetTransform( id, V( Position ), Q( Rotation ) );

			if ( (changes & BodyChange.Damping) != 0 )
			{
				B3.b3Body_SetLinearDamping( id, LinearDamping );
				B3.b3Body_SetAngularDamping( id, AngularDamping );
				B3.b3Body_SetGravityScale( id, BoxGravityScale );
			}

			if ( (changes & BodyChange.Locks) != 0 )
			{
				B3.b3Body_SetMotionLocks( id, Locks );
				B3.b3Body_SetGravityScale( id, BoxGravityScale );
			}
			if ( (changes & BodyChange.Ccd) != 0 ) B3.b3Body_SetBullet( id, Bullet );

			if ( (changes & BodyChange.Space) != 0 && B3.b3Body_IsEnabled( id ) != Enabled )
			{
				if ( Enabled )
				{
					B3.b3Body_SetTransform( id, V( Position ), Q( Rotation ) );
					B3.b3Body_Enable( id );
					changes |= BodyChange.Velocity | BodyChange.Sleep;
				}
				else
				{
					// Box3D reports nothing for a body that leaves: its pairs end here
					world.EndPairsOf( this );
					B3.b3Body_Disable( id );
				}
			}
		}

		if ( (changes & BodyChange.Shapes) != 0 )
		{
			// Pairs are kept by shape, so touching shapes rebuilt in place go on touching
			foreach ( var shape in Shapes ) world.DestroyShape( shape );
			foreach ( var shape in Shapes )
			{
				var started = System.Diagnostics.Stopwatch.GetTimestamp();
				CreateShape( world, shape );
				PhysicsStats.ShapeCreated( shape.Kind, System.Diagnostics.Stopwatch.GetTimestamp() - started );
			}
			changes |= BodyChange.Mass;
		}
		else
		{
			if ( (changes & BodyChange.Filter) != 0 )
			{
				foreach ( var shape in Shapes )
					if ( shape.B3Created ) B3.b3Shape_SetFilter( shape.B3Shape, world.Filter.FilterOf( shape ), true );
			}

			if ( (changes & BodyChange.Surfaces) != 0 )
			{
				foreach ( var shape in Shapes )
					if ( shape.B3Created ) ApplyMaterials( shape );
			}
		}

		if ( (changes & (BodyChange.Mass | BodyChange.Locks)) != 0 && Type == PhysicsBodyType.Dynamic ) ApplyMass();

		if ( (changes & BodyChange.Velocity) != 0 && Type != PhysicsBodyType.Static )
		{
			B3.b3Body_SetLinearVelocity( B3Body, V( LinearVelocity ) );
			B3.b3Body_SetAngularVelocity( B3Body, V( AngularVelocity ) );
		}

		if ( (changes & BodyChange.Sleep) != 0 && Type != PhysicsBodyType.Static && Enabled )
		{
			B3.b3Body_SetSleepThreshold( B3Body, SleepThreshold );
			B3.b3Body_EnableSleep( B3Body, AutoSleep );
			B3.b3Body_SetAwake( B3Body, !Sleeping );
		}
	}

	// Box3D zeroes locked velocities after solving, so contacts still push a locked body: a body locked on every axis gets much more mass (inertia), the immovable support s&box's locks describe
	void ApplyMass()
	{
		var (moments, axes) = Inertia;
		var tensor = MassProperties.FromPrincipal( moments, axes );
		if ( LockRoll && LockPitch && LockYaw ) tensor *= LockedScale;
		var data = new b3MassData
		{
			mass = LockX && LockY && LockZ ? Mass * LockedScale : Mass,
			center = V( LocalMassCenter ),
			inertia = new b3Matrix3
			{
				cx = new b3Vec3 { x = tensor.M11, y = tensor.M21, z = tensor.M31 },
				cy = new b3Vec3 { x = tensor.M12, y = tensor.M22, z = tensor.M32 },
				cz = new b3Vec3 { x = tensor.M13, y = tensor.M23, z = tensor.M33 },
			},
		};
		B3.b3Body_SetMassData( B3Body, data );
	}

	const float LockedScale = 1e6f;

	internal void DestroyNative( PhysicsWorld world )
	{
		if ( !B3Created ) return;
		foreach ( var shape in Shapes )
		{
			if ( !shape.B3Created ) continue;
			world.FreeShapeSlot( shape.B3Slot );
			world.Sensors.Remove( shape );
		}

		world.FreeBodySlot( b3Slot );
		if ( world.HasWorld && B3.b3Body_IsValid( B3Body ) ) B3.b3DestroyBody( B3Body );
		ForgetNative();
	}

	internal void ForgetNative()
	{
		foreach ( var shape in Shapes ) shape.ForgetNative();
		B3Created = false;
		B3Body = default;
		b3Slot = 0;
		AddChanges( BodyChange.All );
	}

	static b3SurfaceMaterial Material( PhysicsShape shape, int surfaceIndex )
	{
		var surface = SurfacePropertyController.Instance.Get( surfaceIndex ) ?? shape.Surface;
		var material = B3.b3DefaultSurfaceMaterial();
		material.friction = shape.Friction >= 0 ? shape.Friction : surface?.Friction ?? 0.8f;
		material.restitution = shape.Elasticity >= 0 ? shape.Elasticity : surface?.Elasticity ?? 0f;
		if ( shape.RollingResistance >= 0 ) material.rollingResistance = shape.RollingResistance;
		material.tangentVelocity = V( shape.LocalVelocity );
		material.userMaterialId = (ulong)Math.Max( 0, surfaceIndex );
		return material;
	}

	static int MaterialSlots( PhysicsShape shape ) => shape.Kind switch
	{
		ShapeKind.Mesh => (shape.Mesh?.MaxMaterial ?? -1) + 1,
		ShapeKind.HeightField when shape.HeightField is { } field => field.MaxMaterial() + 1,
		_ => 0,
	};

	static unsafe void ApplyMaterials( PhysicsShape shape )
	{
		var slots = MaterialSlots( shape );
		if ( slots <= 1 )
		{
			B3.b3Shape_SetSurfaceMaterial( shape.B3Shape, Material( shape, slots == 1 ? shape.SurfaceOfMaterial( 0 ) : shape.SurfaceIndex ) );
			return;
		}

		for ( int i = 0; i < slots; i++ ) B3.b3Shape_SetMeshMaterial( shape.B3Shape, Material( shape, shape.SurfaceOfMaterial( i ) ), i );
	}

	unsafe void CreateShape( PhysicsWorld world, PhysicsShape shape )
	{
		var def = B3.b3DefaultShapeDef();
		def.baseMaterial = Material( shape, shape.SurfaceIndex );
		// s&box densities are kg/m³; Box3D's volumes are in cubic inches. Mass comes from the module (ApplyMass)
		def.density = (shape.Surface?.Density ?? 1000f) * Units.CubicMetresPerCubicInch;
		def.updateBodyMass = false;
		def.filter = world.Filter.FilterOf( shape );
		def.isSensor = shape.IsSensor;
		// Sensors see only shapes that ask to be seen; every shape is
		def.enableSensorEvents = true;
		def.enableContactEvents = false;

		var slot = world.TakeSlot( shape );
		def.userData = (void*)(nint)slot;

		var slots = MaterialSlots( shape );
		var materials = stackalloc b3SurfaceMaterial[Math.Max( slots, 1 )];
		if ( slots > 1 )
		{
			for ( int i = 0; i < slots; i++ ) materials[i] = Material( shape, shape.SurfaceOfMaterial( i ) );
			def.materials = materials;
			def.materialCount = slots;
		}
		else if ( slots == 1 )
		{
			def.baseMaterial = Material( shape, shape.SurfaceOfMaterial( 0 ) );
		}

		var id = default( b3ShapeId );
		switch ( shape.Kind )
		{
			case ShapeKind.Sphere:
				{
					var sphere = new b3Sphere { center = V( shape.Center ), radius = shape.Radius };
					id = B3.b3CreateSphereShape( B3Body, &def, &sphere );
					break;
				}
			case ShapeKind.Capsule:
				{
					var capsule = new b3Capsule { center1 = V( shape.PointA ), center2 = V( shape.PointB ), radius = shape.Radius };
					id = B3.b3CreateCapsuleShape( B3Body, &def, &capsule );
					break;
				}
			case ShapeKind.Box:
				{
					var box = B3.b3MakeBoxHull( shape.Extents.x, shape.Extents.y, shape.Extents.z );
					id = B3.b3CreateTransformedHullShape( B3Body, &def, &box.@base, T( shape.Local.Position, shape.Local.Rotation ), One );
					break;
				}
			case ShapeKind.Hull when shape.Hull is { IsValid: true }:
				{
					shape.SharedHull ??= SharedHull.Of( shape.Hull );
					var hull = shape.SharedHull.Native;
					PhysicsStats.Placed( shape.Local.Scale );
					if ( hull is not null ) id = B3.b3CreateTransformedHullShape( B3Body, &def, hull, T( shape.Local.Position, shape.Local.Rotation ), V( shape.Local.Scale ) );
					break;
				}
			case ShapeKind.Mesh when shape.Vertices is { Length: >= 3 } && shape.Indices is { Length: >= 3 }:
				{
					shape.Mesh ??= SharedMesh.Own( shape.Vertices, shape.Indices, shape.TriangleMaterials );
					var mesh = shape.Mesh.Native;
					if ( mesh is null ) break;
					PhysicsStats.Placed( shape.Mesh.Scale );
					id = B3.b3CreateMeshShape( B3Body, &def, mesh, V( shape.Mesh.Scale ) );
					// Box3D points at the mesh data: it lives while this shape does
					shape.LiveMesh = shape.Mesh;
					break;
				}
			case ShapeKind.HeightField when shape.HeightField is { } field:
				{
					var data = field.CreateNative();
					if ( data is null ) break;
					id = B3.b3CreateHeightFieldShape( B3Body, &def, data );
					if ( id.index1 == 0 ) HeightFieldData.DestroyNative( data );
					else shape.B3HeightField = data;
					break;
				}
		}

		if ( id.index1 == 0 )
		{
			PhysicsStats.NoCollider();
			world.FreeShapeSlot( slot );
			return;
		}

		shape.B3Shape = id;
		shape.B3Slot = slot;
		shape.B3Created = true;
		if ( shape.Trigger ) world.Sensors.Add( shape );
	}
}

partial class PhysicsShape
{
	internal b3ShapeId B3Shape;
	internal bool B3Created;
	internal int B3Slot;

	internal SharedMesh LiveMesh;

	internal unsafe b3HeightFieldData* B3HeightField;

	internal unsafe void ForgetNative()
	{
		B3Created = false;
		B3Shape = default;
		B3Slot = 0;
		LiveMesh = null;
		HeightFieldData.DestroyNative( B3HeightField );
		B3HeightField = null;
	}
}

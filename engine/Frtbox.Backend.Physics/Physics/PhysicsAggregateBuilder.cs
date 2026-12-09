namespace Frtbox.Backend.Physics;

internal static class PhysicsAggregateBuilder
{
	public static PhysAggregateInstance Build( PhysicsWorld world, PhysicsAggregateDescription description, Transform at, PhysicsMotionType motion )
	{
		var aggregate = new PhysAggregateInstance( world );
		var type = motion switch
		{
			PhysicsMotionType.Static => PhysicsBodyType.Static,
			PhysicsMotionType.Keyframed => PhysicsBodyType.Keyframed,
			_ => PhysicsBodyType.Dynamic,
		};

		foreach ( var part in description.Parts )
		{
			var body = (PhysicsBody)((IIPhysicsWorld)world).AddBody();
			var tx = at.ToWorld( part.Transform );
			body.Type = type;
			body.Position = tx.Position;
			body.Rotation = tx.Rotation;
			body.MassOverride = part.Mass > 0 ? part.Mass : 0;
			body.LinearDamping = part.LinearDamping;
			body.AngularDamping = part.AngularDamping;
			body.InertiaScale = part.InertiaScale > 0 ? part.InertiaScale : 1;

			foreach ( var shape in part.Shapes ) AddShape( body, shape, part.Surface );
			body.Change( BodyChange.All );
			aggregate.Add( body, part.Name );
		}

		foreach ( var j in description.Joints )
		{
			if ( (uint)j.Body1 >= (uint)aggregate.Bodies.Count || (uint)j.Body2 >= (uint)aggregate.Bodies.Count ) continue;
			IIPhysicsWorld w = world;
			var a = aggregate.Bodies[j.Body1];
			var b = aggregate.Bodies[j.Body2];
			IIPhysicsJoint joint = j.Kind switch
			{
				PhysicsAggregateDescription.JointKind.Hinge => w.AddRevoluteJoint( a, b, j.Frame1, j.Frame2 ),
				PhysicsAggregateDescription.JointKind.BallSocket => w.AddSphericalJoint( a, b, j.Frame1, j.Frame2 ),
				// A model's slider runs along its frames' Z, a prismatic joint along frame X
				PhysicsAggregateDescription.JointKind.Slider => w.AddPrismaticJoint( a, b, SliderFrame( j.Frame1 ), SliderFrame( j.Frame2 ) ),
				PhysicsAggregateDescription.JointKind.Filter => w.AddFilterJoint( a, b ),
				_ => w.AddWeldJoint( a, b, j.Frame1, j.Frame2 ),
			};

			joint.SetEnableCollision( j.EnableCollision && j.Kind != PhysicsAggregateDescription.JointKind.Filter );
			if ( j.Friction > 0 ) joint.SetFriction( j.Friction );
			if ( j.EnableLimit )
			{
				switch ( j.Kind )
				{
					case PhysicsAggregateDescription.JointKind.Hinge:
						joint.SetTwistLimits( j.Min, j.Max );
						joint.SetTwistLimitEnabled( true );
						break;
					case PhysicsAggregateDescription.JointKind.Slider:
						joint.SetLinearLimits( j.Min, j.Max );
						joint.SetLinearLimitEnabled( true );
						break;
					case PhysicsAggregateDescription.JointKind.BallSocket:
						joint.SetSwingLimit( j.Swing );
						joint.SetSwingLimitEnabled( true );
						joint.SetTwistLimits( j.TwistMin, j.TwistMax );
						joint.SetTwistLimitEnabled( true );
						break;
				}
			}

			ApplyDrive( joint, j, a );
			aggregate.Joints.Add( (PhysicsJoint)joint );
		}

		return aggregate;
	}

	static Transform SliderFrame( Transform frame ) => frame.WithRotation( frame.Rotation * Rotation.FromPitch( -90 ) );

	// Mapped as upstream's joint components call the same natives
	static void ApplyDrive( IIPhysicsJoint joint, PhysicsAggregateDescription.Joint j, PhysicsBody body1 )
	{
		var axis = body1.Rotation * j.Frame1.Rotation * Vector3.Up;
		switch ( j.Kind )
		{
			case PhysicsAggregateDescription.JointKind.Hinge when j.AngularMotor:
				if ( j.AngularMotorIsSpring ) joint.SetAngularSpring( new Vector3( j.AngularTargetAngle.DegreeToRadian(), j.AngularSpring.x, j.AngularSpring.y ) );
				else joint.SetAngularMotor( Vector3.Dot( j.AngularTargetVelocity, axis ), j.MaxTorque );
				break;
			case PhysicsAggregateDescription.JointKind.Slider when j.LinearMotor:
				if ( j.LinearMotorIsSpring ) joint.SetLinearSpring( new Vector3( j.LinearSpring.x, j.LinearSpring.y, j.LinearTargetPosition ) );
				else joint.SetLinearMotor( Vector3.Dot( j.LinearTargetVelocity, axis ), j.MaxForce );
				break;
			case PhysicsAggregateDescription.JointKind.BallSocket when j.AngularMotor:
				if ( j.AngularMotorIsSpring ) joint.SetTargetRotation( j.AngularTargetRotation, j.AngularSpring.x, j.AngularSpring.y );
				else joint.SetMotorVelocity( j.AngularTargetVelocity, j.MaxTorque );
				break;
			case PhysicsAggregateDescription.JointKind.Fixed:
				joint.SetLinearSpring( j.LinearSpring );
				joint.SetAngularSpring( j.AngularSpring );
				break;
		}
	}

	static void AddShape( PhysicsBody body, PhysicsAggregateDescription.Shape s, string partSurface )
	{
		var settings = new PhysicsShapeSettings();
		var surface = SurfacePropertyController.Instance.Find( s.Surface ?? partSurface );
		settings.SurfaceIndex = surface?.Index ?? 0;
		IIPhysicsBody b = body;

		PhysicsShape shape = s.Kind switch
		{
			PhysicsAggregateDescription.ShapeKind.Sphere => (PhysicsShape)b.AddSphereShape( s.A, s.Radius, settings ),
			PhysicsAggregateDescription.ShapeKind.Capsule => (PhysicsShape)b.AddCapsuleShape( s.A, s.B, s.Radius, settings ),
			PhysicsAggregateDescription.ShapeKind.Box => (PhysicsShape)b.AddBoxShape( s.Local.Position, s.Local.Rotation, s.Extents, settings ),
			PhysicsAggregateDescription.ShapeKind.Hull => body.AddHull( s.Points, s.Local, settings, s ),
			_ => AddMesh( body, s, settings ),
		};

		if ( shape is null ) return;
		foreach ( var tag in s.Tags ) shape.Tags.Add( StringToken.FindOrCreate( tag ) );

		if ( s.Surfaces is { Length: > 0 } surfaces )
		{
			var indices = new int[surfaces.Length];
			for ( int i = 0; i < surfaces.Length; i++ ) indices[i] = SurfacePropertyController.Instance.Find( surfaces[i] )?.Index ?? -1;
			shape.MaterialSurfaces = indices;
		}
	}

	static PhysicsShape AddMesh( PhysicsBody body, PhysicsAggregateDescription.Shape s, in PhysicsShapeSettings settings )
	{
		if ( s.Points.Length == 0 || s.Triangles.Length < 3 ) return null;
		var (vertices, indices) = MeshPlacements.For( s, s.Local, s.Points, s.Triangles );
		var shape = new PhysicsShape( body, ShapeKind.Mesh )
		{
			Vertices = vertices,
			Indices = indices,
			TriangleMaterials = s.TriangleMaterials,
			Mesh = SharedMesh.For( s, s.Local, s.Points, s.Triangles, s.TriangleMaterials ),
		};
		return body.AddShape( shape, settings );
	}
}

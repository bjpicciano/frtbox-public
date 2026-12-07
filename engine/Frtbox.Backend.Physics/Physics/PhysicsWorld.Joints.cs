using System.Runtime.InteropServices;
using Frtbox.Box3D;
using static Frtbox.Backend.Physics.Box3DRuntime;
using JointKind = Sandbox.PhysicsJointType;

namespace Frtbox.Backend.Physics;

partial class PhysicsWorld
{
	internal readonly List<PhysicsJoint> Joints = [];
	readonly List<PhysicsJoint> dirtyJoints = [];
	readonly List<PhysicsJoint> freedJoints = [];
	readonly HashSet<string> unsupportedLogged = [];

	readonly List<PhysicsJoint> jointSlots = [null];
	readonly Stack<int> freeJointSlots = new();

	b3BodyId groundBody;

	internal void Unsupported( string what )
	{
		lock ( unsupportedLogged )
			if ( !unsupportedLogged.Add( what ) ) return;
		Runtime.Log( $"Physics: {what} are not supported; ignored" );
	}

	IEnumerable<PhysicsJoint> JointsOf( PhysicsBody body )
	{
		PhysicsJoint[] all;
		lock ( pendingSync ) all = [.. Joints];
		foreach ( var j in all )
			if ( j.Body1 == body || j.Body2 == body ) yield return j;
	}

	PhysicsJoint AddJoint( JointKind kind, JointShape shape, string handleType, IIPhysicsBody a, IIPhysicsBody b, Transform frame1, Transform frame2 )
	{
		var body1 = a as PhysicsBody ?? referenceBody;
		var body2 = b as PhysicsBody ?? referenceBody;
		var joint = new PhysicsJoint( this, kind, shape, handleType, body1, body2, frame1, frame2 );
		lock ( pendingSync )
		{
			Joints.Add( joint );
			dirtyJoints.Add( joint );
		}
		hasPending = true;
		body1?.WakeForChange();
		body2?.WakeForChange();
		return joint;
	}

	internal void JointChanged( PhysicsJoint joint )
	{
		lock ( pendingSync ) if ( !dirtyJoints.Contains( joint ) ) dirtyJoints.Add( joint );
		hasPending = true;
	}

	internal void JointFreed( PhysicsJoint joint ) => RemoveJoint( joint, false );

	void RemoveJoint( PhysicsJoint joint, bool free = true )
	{
		if ( joint.Removed ) return;
		joint.Removed = true;
		lock ( pendingSync )
		{
			Joints.Remove( joint );
			dirtyJoints.Remove( joint );
			freedJoints.Add( joint );
		}
		hasPending = true;
		joint.Body1?.WakeForChange();
		joint.Body2?.WakeForChange();
		if ( free ) joint.Free();
	}

	void FreeRemovedJoints()
	{
		PhysicsJoint[] freed;
		lock ( pendingSync )
		{
			if ( freedJoints.Count == 0 ) return;
			freed = [.. freedJoints];
			freedJoints.Clear();
		}

		foreach ( var joint in freed ) DestroyJoint( joint );
	}

	void DestroyJoint( PhysicsJoint joint )
	{
		if ( !joint.B3Created ) return;
		Free( jointSlots, freeJointSlots, joint.B3Slot );
		if ( HasWorld && B3.b3Joint_IsValid( joint.B3Joint ) ) B3.b3DestroyJoint( joint.B3Joint, true );
		joint.ForgetNative();
	}

	void SyncJoints()
	{
		PhysicsJoint[] dirty;
		lock ( pendingSync )
		{
			if ( dirtyJoints.Count == 0 ) return;
			dirty = [.. dirtyJoints];
			dirtyJoints.Clear();
		}

		foreach ( var joint in dirty )
		{
			if ( joint.Removed ) continue;
			if ( joint.B3Created && (!B3.b3Joint_IsValid( joint.B3Joint ) || !SameBodies( joint )) ) DestroyJoint( joint );
			if ( joint.B3Created ) Apply( joint );
			else Create( joint );
		}
	}

	bool SameBodies( PhysicsJoint joint )
	{
		var a = B3.b3Joint_GetBodyA( joint.B3Joint );
		var b = B3.b3Joint_GetBodyB( joint.B3Joint );
		return SameBody( a, BodyIdOf( joint.Body1 ) ) && SameBody( b, BodyIdOf( joint.Body2 ) );
	}

	static bool SameBody( b3BodyId a, b3BodyId b ) => a.index1 == b.index1 && a.world0 == b.world0 && a.generation == b.generation;

	unsafe b3BodyId BodyIdOf( PhysicsBody body )
	{
		if ( body is not null && body.World == this && !body.Removed ) return body.B3Created ? body.B3Body : default;
		if ( groundBody.index1 == 0 || !B3.b3Body_IsValid( groundBody ) )
		{
			var def = B3.b3DefaultBodyDef();
			groundBody = B3.b3CreateBody( Id, &def );
		}
		return groundBody;
	}

	unsafe void Create( PhysicsJoint joint )
	{
		var a = BodyIdOf( joint.Body1 );
		var b = BodyIdOf( joint.Body2 );
		if ( a.index1 == 0 || b.index1 == 0 ) return;

		var slot = Take( jointSlots, freeJointSlots, joint );
		void Fill( ref b3JointDef d )
		{
			d.bodyIdA = a;
			d.bodyIdB = b;
			d.localFrameA = T( joint.Frame1 );
			d.localFrameB = T( joint.Frame2 );
			d.collideConnected = joint.CollisionEnabled;
			d.forceThreshold = joint.MaxLinearImpulse;
			d.torqueThreshold = joint.MaxAngularImpulse;
			d.userData = (void*)(nint)slot;
		}

		b3JointId id;
		switch ( joint.Shape )
		{
			case JointShape.Weld:
				{
					var def = B3.b3DefaultWeldJointDef();
					Fill( ref def.@base );
					id = B3.b3CreateWeldJoint( Id, &def );
					break;
				}
			case JointShape.Distance:
				{
					var def = B3.b3DefaultDistanceJointDef();
					Fill( ref def.@base );
					// Free between its limits unless a spring is set: a rope, not a rod
					def.length = MathF.Max( (joint.Body1?.Transform.PointToWorld( joint.Frame1.Position ) ?? joint.Frame1.Position).Distance( joint.Body2?.Transform.PointToWorld( joint.Frame2.Position ) ?? joint.Frame2.Position ), 0.01f );
					def.enableSpring = true;
					def.hertz = 0;
					id = B3.b3CreateDistanceJoint( Id, &def );
					break;
				}
			case JointShape.Revolute:
				{
					var def = B3.b3DefaultRevoluteJointDef();
					Fill( ref def.@base );
					id = B3.b3CreateRevoluteJoint( Id, &def );
					break;
				}
			case JointShape.Prismatic:
				{
					var def = B3.b3DefaultPrismaticJointDef();
					Fill( ref def.@base );
					id = B3.b3CreatePrismaticJoint( Id, &def );
					break;
				}
			case JointShape.Spherical:
				{
					var def = B3.b3DefaultSphericalJointDef();
					Fill( ref def.@base );
					id = B3.b3CreateSphericalJoint( Id, &def );
					break;
				}
			case JointShape.Motor:
				{
					var def = joint.MotorDef;
					Fill( ref def.@base );
					id = B3.b3CreateMotorJoint( Id, &def );
					break;
				}
			case JointShape.Wheel:
				{
					var def = joint.WheelDef;
					Fill( ref def.@base );
					id = B3.b3CreateWheelJoint( Id, &def );
					break;
				}
			case JointShape.Parallel:
				{
					var def = joint.ParallelDef;
					Fill( ref def.@base );
					id = B3.b3CreateParallelJoint( Id, &def );
					break;
				}
			default:
				{
					var def = B3.b3DefaultFilterJointDef();
					Fill( ref def.@base );
					id = B3.b3CreateFilterJoint( Id, &def );
					break;
				}
		}

		if ( id.index1 == 0 )
		{
			Free( jointSlots, freeJointSlots, slot );
			return;
		}

		joint.B3Joint = id;
		joint.B3Slot = slot;
		joint.B3Created = true;
		Apply( joint );
	}

	void Apply( PhysicsJoint joint )
	{
		var id = joint.B3Joint;
		B3.b3Joint_SetLocalFrameA( id, T( joint.Frame1 ) );
		B3.b3Joint_SetLocalFrameB( id, T( joint.Frame2 ) );
		B3.b3Joint_SetCollideConnected( id, joint.CollisionEnabled );
		B3.b3Joint_SetForceThreshold( id, joint.MaxLinearImpulse );
		B3.b3Joint_SetTorqueThreshold( id, joint.MaxAngularImpulse );

		switch ( joint.Shape )
		{
			case JointShape.Weld:
				B3.b3WeldJoint_SetLinearHertz( id, joint.LinearSpring.x );
				B3.b3WeldJoint_SetLinearDampingRatio( id, joint.LinearSpring.y );
				B3.b3WeldJoint_SetAngularHertz( id, joint.AngularSpring.x );
				B3.b3WeldJoint_SetAngularDampingRatio( id, joint.AngularSpring.y );
				break;

			case JointShape.Distance:
				if ( joint.LinearSpring.x > 0 || joint.LinearSpring.z > 0 )
				{
					// (hertz, damping ratio, rest length)
					if ( joint.LinearSpring.z > 0 && joint.LinearSpring.z < float.MaxValue ) B3.b3DistanceJoint_SetLength( id, joint.LinearSpring.z );
					B3.b3DistanceJoint_SetSpringHertz( id, joint.LinearSpring.x );
					B3.b3DistanceJoint_SetSpringDampingRatio( id, joint.LinearSpring.y );
				}
				B3.b3DistanceJoint_EnableSpring( id, true );
				B3.b3DistanceJoint_EnableLimit( id, joint.LimitEnabled );
				if ( joint.LimitEnabled ) B3.b3DistanceJoint_SetLengthRange( id, joint.MinLength, joint.MaxLength );
				if ( joint.ForceRangeSet ) B3.b3DistanceJoint_SetSpringForceRange( id, joint.MinForce, joint.MaxForce );
				break;

			case JointShape.Revolute:
				B3.b3RevoluteJoint_SetLimits( id, joint.MinLength, joint.MaxLength );
				B3.b3RevoluteJoint_EnableLimit( id, joint.LimitEnabled );
				B3.b3RevoluteJoint_EnableSpring( id, joint.Drive == JointDrive.Spring );
				B3.b3RevoluteJoint_EnableMotor( id, joint.Drive is JointDrive.Motor or JointDrive.Friction );
				if ( joint.Drive == JointDrive.Spring )
				{
					B3.b3RevoluteJoint_SetTargetAngle( id, joint.SpringTarget );
					B3.b3RevoluteJoint_SetSpringHertz( id, joint.SpringHertz );
					B3.b3RevoluteJoint_SetSpringDampingRatio( id, joint.SpringDamping );
				}
				else if ( joint.Drive == JointDrive.Motor )
				{
					B3.b3RevoluteJoint_SetMotorSpeed( id, joint.MotorSpeed );
					B3.b3RevoluteJoint_SetMaxMotorTorque( id, joint.MotorMax );
				}
				else if ( joint.Drive == JointDrive.Friction )
				{
					B3.b3RevoluteJoint_SetMotorSpeed( id, 0 );
					B3.b3RevoluteJoint_SetMaxMotorTorque( id, FrictionTorque( joint, true ) );
				}
				break;

			case JointShape.Prismatic:
				B3.b3PrismaticJoint_SetLimits( id, joint.MinLength, joint.MaxLength );
				B3.b3PrismaticJoint_EnableLimit( id, joint.LimitEnabled );
				B3.b3PrismaticJoint_EnableSpring( id, joint.Drive == JointDrive.Spring );
				B3.b3PrismaticJoint_EnableMotor( id, joint.Drive is JointDrive.Motor or JointDrive.Friction );
				if ( joint.Drive == JointDrive.Spring )
				{
					B3.b3PrismaticJoint_SetSpringHertz( id, joint.SpringHertz );
					B3.b3PrismaticJoint_SetSpringDampingRatio( id, joint.SpringDamping );
					B3.b3PrismaticJoint_SetTargetTranslation( id, joint.SpringTarget );
				}
				else if ( joint.Drive == JointDrive.Motor )
				{
					B3.b3PrismaticJoint_SetMotorSpeed( id, joint.MotorSpeed );
					B3.b3PrismaticJoint_SetMaxMotorForce( id, joint.MotorMax );
				}
				else if ( joint.Drive == JointDrive.Friction )
				{
					B3.b3PrismaticJoint_SetMotorSpeed( id, 0 );
					B3.b3PrismaticJoint_SetMaxMotorForce( id, FrictionForce( joint ) );
				}
				break;

			case JointShape.Spherical:
				B3.b3SphericalJoint_SetConeLimit( id, joint.SwingLimit * MathF.PI / 180 );
				B3.b3SphericalJoint_EnableConeLimit( id, joint.SwingLimitEnabled );
				B3.b3SphericalJoint_SetTwistLimits( id, joint.TwistMin * MathF.PI / 180, joint.TwistMax * MathF.PI / 180 );
				B3.b3SphericalJoint_EnableTwistLimit( id, joint.TwistLimitEnabled );
				B3.b3SphericalJoint_EnableSpring( id, joint.Drive == JointDrive.Spring );
				B3.b3SphericalJoint_EnableMotor( id, joint.Drive is JointDrive.Motor or JointDrive.Friction );
				if ( joint.Drive == JointDrive.Spring )
				{
					B3.b3SphericalJoint_SetTargetRotation( id, Q( joint.SpringRotation ) );
					B3.b3SphericalJoint_SetSpringHertz( id, joint.SpringHertz );
					B3.b3SphericalJoint_SetSpringDampingRatio( id, joint.SpringDamping );
				}
				else if ( joint.Drive == JointDrive.Motor )
				{
					B3.b3SphericalJoint_SetMotorVelocity( id, V( joint.MotorVelocity ) );
					B3.b3SphericalJoint_SetMaxMotorTorque( id, joint.MotorMax );
				}
				else if ( joint.Drive == JointDrive.Friction )
				{
					B3.b3SphericalJoint_SetMotorVelocity( id, default );
					B3.b3SphericalJoint_SetMaxMotorTorque( id, FrictionTorque( joint, false ) );
				}
				break;

			case JointShape.Motor:
				{
					var d = joint.MotorDef;
					B3.b3MotorJoint_SetLinearVelocity( id, d.linearVelocity );
					B3.b3MotorJoint_SetAngularVelocity( id, d.angularVelocity );
					B3.b3MotorJoint_SetMaxVelocityForce( id, d.maxVelocityForce );
					B3.b3MotorJoint_SetMaxVelocityTorque( id, d.maxVelocityTorque );
					B3.b3MotorJoint_SetLinearHertz( id, d.linearHertz );
					B3.b3MotorJoint_SetLinearDampingRatio( id, d.linearDampingRatio );
					B3.b3MotorJoint_SetAngularHertz( id, d.angularHertz );
					B3.b3MotorJoint_SetAngularDampingRatio( id, d.angularDampingRatio );
					B3.b3MotorJoint_SetMaxSpringForce( id, d.maxSpringForce );
					B3.b3MotorJoint_SetMaxSpringTorque( id, d.maxSpringTorque );
					break;
				}

			case JointShape.Wheel:
				{
					var d = joint.WheelDef;
					B3.b3WheelJoint_EnableSuspension( id, d.enableSuspensionSpring );
					B3.b3WheelJoint_SetSuspensionHertz( id, d.suspensionHertz );
					B3.b3WheelJoint_SetSuspensionDampingRatio( id, d.suspensionDampingRatio );
					B3.b3WheelJoint_SetSuspensionLimits( id, d.lowerSuspensionLimit, d.upperSuspensionLimit );
					B3.b3WheelJoint_EnableSuspensionLimit( id, d.enableSuspensionLimit );
					B3.b3WheelJoint_EnableSpinMotor( id, d.enableSpinMotor );
					B3.b3WheelJoint_SetSpinMotorSpeed( id, d.spinSpeed );
					B3.b3WheelJoint_SetMaxSpinTorque( id, d.maxSpinTorque );
					B3.b3WheelJoint_EnableSteering( id, d.enableSteering );
					B3.b3WheelJoint_SetSteeringHertz( id, d.steeringHertz );
					B3.b3WheelJoint_SetSteeringDampingRatio( id, d.steeringDampingRatio );
					B3.b3WheelJoint_SetMaxSteeringTorque( id, d.maxSteeringTorque );
					B3.b3WheelJoint_SetSteeringLimits( id, d.lowerSteeringLimit, d.upperSteeringLimit );
					B3.b3WheelJoint_EnableSteeringLimit( id, d.enableSteeringLimit );
					B3.b3WheelJoint_SetTargetSteeringAngle( id, d.targetSteeringAngle );
					break;
				}

			case JointShape.Parallel:
				B3.b3ParallelJoint_SetSpringHertz( id, joint.ParallelDef.hertz );
				B3.b3ParallelJoint_SetSpringDampingRatio( id, joint.ParallelDef.dampingRatio );
				B3.b3ParallelJoint_SetMaxTorque( id, joint.ParallelDef.maxTorque );
				break;
		}

		B3.b3Joint_WakeBodies( id );
	}

	// As upstream's 2D joint makes it
	float FrictionForce( PhysicsJoint joint )
	{
		var body = joint.Body2;
		var mass = body is { IsDynamic: true } ? body.Mass : 0;
		return joint.Friction * mass * Gravity.Length;
	}

	// As upstream's 2D joint makes it
	float FrictionTorque( PhysicsJoint joint, bool hinge )
	{
		var body = joint.Body2;
		if ( body is not { IsDynamic: true } ) return 0;
		var mass = body.Mass;
		var (moments, axes) = body.Inertia;
		float inertia;
		if ( hinge )
		{
			var axis = (axes.Inverse * (joint.Frame2.Rotation * Vector3.Up)).Normal;
			inertia = moments.x * axis.x * axis.x + moments.y * axis.y * axis.y + moments.z * axis.z * axis.z;
		}
		else
		{
			inertia = (moments.x + moments.y + moments.z) / 3;
		}

		var jointLever = body.LocalMassCenter.Distance( joint.Frame2.Position );
		var inertiaLever = mass > 0 ? MathF.Sqrt( inertia / mass ) : 0;
		var gravityScale = body.GravityEnabled ? body.GravityScale : 0;
		return FrictionForce( joint ) * gravityScale * MathF.Max( inertiaLever, jointLever );
	}

	unsafe void CheckJointBreaks()
	{
		var events = B3.b3World_GetJointEvents( Id );
		for ( int i = 0; i < events.count; i++ )
		{
			var slot = (nint)events.jointEvents[i].userData;
			var joint = (ulong)slot < (ulong)jointSlots.Count ? jointSlots[(int)slot] : null;
			if ( joint is null || joint.Removed || pendingBreaks.Contains( joint ) ) continue;
			pendingBreaks.Add( joint );
		}
	}

	readonly List<PhysicsJoint> pendingBreaks = [];

	void DeliverJointBreaks()
	{
		if ( pendingBreaks.Count == 0 ) return;
		var broken = pendingBreaks.ToArray();
		pendingBreaks.Clear();
		foreach ( var joint in broken )
		{
			if ( joint.Removed ) continue;
			Bindings.ManagedCall.PhysicsEngine.OnPhysicsJointBreak( joint );
		}
	}

	void IIPhysicsWorld.RemoveJoint( IIPhysicsJoint pJoint )
	{
		if ( pJoint is PhysicsJoint joint && joint.World == this ) RemoveJoint( joint );
	}

	IIPhysicsJoint IIPhysicsWorld.AddWeldJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.WELD_JOINT, JointShape.Weld, "PhysicsWeldJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddSpringJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.SPRING, JointShape.Distance, "PhysicsSpringJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddRevoluteJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.REVOLUTE_JOINT, JointShape.Revolute, "PhysicsRevoluteJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddPrismaticJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.PRISMATIC_JOINT, JointShape.Prismatic, "PhysicsPrismaticJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddSphericalJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.SPHERICAL_JOINT, JointShape.Spherical, "PhysicsSphericalJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddMotorJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.GENERIC_JOINT, JointShape.Motor, "PhysicsMotorJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddWheelJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.GENERIC_JOINT, JointShape.Wheel, "PhysicsWheelJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddParallelJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2, Transform localFrame1, Transform localFrame2 )
		=> AddJoint( JointKind.GENERIC_JOINT, JointShape.Parallel, "PhysicsParallelJoint", pBody1, pBody2, localFrame1, localFrame2 );

	IIPhysicsJoint IIPhysicsWorld.AddFilterJoint( IIPhysicsBody pBody1, IIPhysicsBody pBody2 )
		=> AddJoint( JointKind.NULL_JOINT, JointShape.Filter, "PhysicsFilterJoint", pBody1, pBody2, global::Transform.Zero, global::Transform.Zero );
}

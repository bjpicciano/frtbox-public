using Frtbox.Box3D;
using static Frtbox.Backend.Physics.Box3DRuntime;

namespace Frtbox.Backend.Physics;

partial class PhysicsJoint
{
	T Live<T>( Func<b3JointId, T> read, T fallback )
	{
		var lockTaken = !World.Lock.IsWriteLockHeld;
		if ( lockTaken ) World.Lock.EnterReadLock();
		try { return B3Created && World.HasWorld && B3.b3Joint_IsValid( B3Joint ) ? read( B3Joint ) : fallback; }
		finally { if ( lockTaken ) World.Lock.ExitReadLock(); }
	}

	IIPhysicsWorld IIPhysicsJoint.GetWorld() => World;
	IIPhysicsBody IIPhysicsJoint.GetBody1() => Body1;
	IIPhysicsBody IIPhysicsJoint.GetBody2() => Body2;

	void IIPhysicsJoint.GetLocalFrameA( out Vector3 position, out Rotation rotation )
	{
		position = Frame1.Position;
		rotation = Frame1.Rotation;
	}

	void IIPhysicsJoint.GetLocalFrameB( out Vector3 position, out Rotation rotation )
	{
		position = Frame2.Position;
		rotation = Frame2.Rotation;
	}

	void IIPhysicsJoint.SetLocalFrameA( Vector3 position, Rotation rotation )
	{
		Frame1 = new Transform( position, rotation.Normal );
		Changed();
	}

	void IIPhysicsJoint.SetLocalFrameB( Vector3 position, Rotation rotation )
	{
		Frame2 = new Transform( position, rotation.Normal );
		Changed();
	}

	void IIPhysicsJoint.SetEnableCollision( bool bEnabled )
	{
		CollisionEnabled = bEnabled;
		Changed();
	}

	bool IIPhysicsJoint.IsCollisionEnabled() => CollisionEnabled;

	PhysicsJointType IIPhysicsJoint.GetType_Native() => Kind;

	void IIPhysicsJoint.SetLinearSpring( Vector3 vec )
	{
		if ( Shape == JointShape.Prismatic )
		{
			// (hertz, damping ratio, target translation): the slider's spring replaces its motor
			Drive = JointDrive.Spring;
			SpringHertz = vec.x;
			SpringDamping = vec.y;
			SpringTarget = vec.z;
		}
		else
		{
			LinearSpring = vec;
		}

		Changed();
	}

	Vector3 IIPhysicsJoint.GetLinearSpring() => Shape == JointShape.Prismatic ? new Vector3( SpringHertz, SpringDamping, SpringTarget ) : LinearSpring;

	void IIPhysicsJoint.SetAngularSpring( Vector3 vec )
	{
		if ( Shape == JointShape.Revolute )
		{
			// (target angle in radians, hertz, damping ratio): the hinge's spring replaces its motor
			Drive = JointDrive.Spring;
			SpringTarget = vec.x;
			SpringHertz = vec.y;
			SpringDamping = vec.z;
		}
		else
		{
			AngularSpring = vec;
		}

		Changed();
	}

	Vector3 IIPhysicsJoint.GetAngularSpring() => Shape == JointShape.Revolute ? new Vector3( SpringTarget, SpringHertz, SpringDamping ) : AngularSpring;

	void IIPhysicsJoint.SetTargetRotation( Rotation rotation, float hertz, float damping )
	{
		if ( Shape == JointShape.Revolute )
		{
			((IIPhysicsJoint)this).SetAngularSpring( new Vector3( rotation.Angles().yaw * MathF.PI / 180, hertz, damping ) );
			return;
		}

		Drive = JointDrive.Spring;
		SpringRotation = rotation.Normal;
		SpringHertz = hertz;
		SpringDamping = damping;
		Changed();
	}

	void IIPhysicsJoint.SetAngularMotor( float targetVelocity, float maxTorque )
	{
		Drive = JointDrive.Motor;
		MotorSpeed = targetVelocity;
		MotorVelocity = new Vector3( 0, 0, targetVelocity );
		MotorMax = maxTorque;
		Changed();
	}

	void IIPhysicsJoint.SetMotorVelocity( Vector3 velocity, float maxTorque )
	{
		Drive = JointDrive.Motor;
		MotorVelocity = velocity;
		MotorSpeed = velocity.z;
		MotorMax = maxTorque;
		Changed();
	}

	void IIPhysicsJoint.SetLinearMotor( float targetVelocity, float maxForce )
	{
		Drive = JointDrive.Motor;
		MotorSpeed = targetVelocity;
		MotorMax = maxForce;
		Changed();
	}

	void IIPhysicsJoint.SetFriction( float f )
	{
		Drive = JointDrive.Friction;
		Friction = MathF.Max( 0, f );
		Changed();
	}

	void IIPhysicsJoint.SetMinLength( float f )
	{
		MinLength = f;
		// A hinge's limit holds while it has width; a slider's and a distance joint's once a bound is set
		LimitEnabled = Shape == JointShape.Revolute ? MaxLength > f : true;
		Changed();
	}

	float IIPhysicsJoint.GetMinLength() => MinLength;

	void IIPhysicsJoint.SetMaxLength( float f )
	{
		MaxLength = f;
		LimitEnabled = Shape == JointShape.Revolute ? f > MinLength : true;
		Changed();
	}

	float IIPhysicsJoint.GetMaxLength() => MaxLength;

	void IIPhysicsJoint.SetMinForce( float f )
	{
		MinForce = f;
		ForceRangeSet = true;
		Changed();
	}

	float IIPhysicsJoint.GetMinForce() => MinForce;

	void IIPhysicsJoint.SetMaxForce( float f )
	{
		MaxForce = f;
		ForceRangeSet = true;
		Changed();
	}

	float IIPhysicsJoint.GetMaxForce() => MaxForce;

	void IIPhysicsJoint.SetSwingLimit( float angleDegrees )
	{
		SwingLimit = angleDegrees;
		Changed();
	}

	void IIPhysicsJoint.SetSwingLimitEnabled( bool enabled )
	{
		SwingLimitEnabled = enabled;
		Changed();
	}

	void IIPhysicsJoint.SetTwistLimits( float minDegrees, float maxDegrees )
	{
		TwistMin = minDegrees;
		TwistMax = maxDegrees;
		if ( Shape == JointShape.Revolute )
		{
			MinLength = minDegrees * MathF.PI / 180;
			MaxLength = maxDegrees * MathF.PI / 180;
		}

		Changed();
	}

	void IIPhysicsJoint.SetTwistLimitEnabled( bool enabled )
	{
		TwistLimitEnabled = enabled;
		if ( Shape == JointShape.Revolute ) LimitEnabled = enabled;
		Changed();
	}

	void IIPhysicsJoint.SetLinearLimits( float min, float max )
	{
		if ( Shape == JointShape.Prismatic )
		{
			MinLength = min;
			MaxLength = max;
		}

		Changed();
	}

	void IIPhysicsJoint.SetLinearLimitEnabled( bool enabled )
	{
		if ( Shape == JointShape.Prismatic ) LimitEnabled = enabled;
		Changed();
	}

	float IIPhysicsJoint.GetAngle() => Shape == JointShape.Revolute ? Live( B3.b3RevoluteJoint_GetAngle, HingeAngle() ) : 0;

	// Native reports Box3D's constraint force as the linear impulse, as upstream's 2D joint does
	float IIPhysicsJoint.GetLinearImpulse() => Live( j => V( B3.b3Joint_GetConstraintForce( j ) ).Length, 0f );

	float IIPhysicsJoint.GetAngularImpulse() => Live( j => V( B3.b3Joint_GetConstraintTorque( j ) ).Length, 0f );

	float IIPhysicsJoint.GetMaxLinearImpulse() => MaxLinearImpulse;
	float IIPhysicsJoint.GetMaxAngularImpulse() => MaxAngularImpulse;

	void IIPhysicsJoint.SetMaxLinearImpulse( float flMaxLinearImpulse )
	{
		MaxLinearImpulse = flMaxLinearImpulse > 0 ? flMaxLinearImpulse : float.MaxValue;
		Changed();
	}

	void IIPhysicsJoint.SetMaxAngularImpulse( float flMaxAngularImpulse )
	{
		MaxAngularImpulse = flMaxAngularImpulse > 0 ? flMaxAngularImpulse : float.MaxValue;
		Changed();
	}

	void SetMotor( Action change )
	{
		change();
		Changed();
	}

	void IIPhysicsJoint.Motor_SetLinearVelocity( Vector3 velocity ) => SetMotor( () => MotorDef.linearVelocity = V( velocity ) );
	void IIPhysicsJoint.Motor_SetAngularVelocity( Vector3 velocity ) => SetMotor( () => MotorDef.angularVelocity = V( velocity ) );
	void IIPhysicsJoint.Motor_SetMaxVelocityForce( float maxForce ) => SetMotor( () => MotorDef.maxVelocityForce = maxForce );
	void IIPhysicsJoint.Motor_SetMaxVelocityTorque( float maxTorque ) => SetMotor( () => MotorDef.maxVelocityTorque = maxTorque );
	void IIPhysicsJoint.Motor_SetLinearHertz( float hertz ) => SetMotor( () => MotorDef.linearHertz = hertz );
	void IIPhysicsJoint.Motor_SetLinearDampingRatio( float damping ) => SetMotor( () => MotorDef.linearDampingRatio = damping );
	void IIPhysicsJoint.Motor_SetAngularHertz( float hertz ) => SetMotor( () => MotorDef.angularHertz = hertz );
	void IIPhysicsJoint.Motor_SetAngularDampingRatio( float damping ) => SetMotor( () => MotorDef.angularDampingRatio = damping );
	void IIPhysicsJoint.Motor_SetMaxSpringForce( float maxForce ) => SetMotor( () => MotorDef.maxSpringForce = maxForce );
	void IIPhysicsJoint.Motor_SetMaxSpringTorque( float maxTorque ) => SetMotor( () => MotorDef.maxSpringTorque = maxTorque );
	Vector3 IIPhysicsJoint.Motor_GetLinearVelocity() => V( MotorDef.linearVelocity );
	Vector3 IIPhysicsJoint.Motor_GetAngularVelocity() => V( MotorDef.angularVelocity );
	float IIPhysicsJoint.Motor_GetMaxVelocityForce() => MotorDef.maxVelocityForce;
	float IIPhysicsJoint.Motor_GetMaxVelocityTorque() => MotorDef.maxVelocityTorque;
	float IIPhysicsJoint.Motor_GetLinearHertz() => MotorDef.linearHertz;
	float IIPhysicsJoint.Motor_GetLinearDampingRatio() => MotorDef.linearDampingRatio;
	float IIPhysicsJoint.Motor_GetAngularHertz() => MotorDef.angularHertz;
	float IIPhysicsJoint.Motor_GetAngularDampingRatio() => MotorDef.angularDampingRatio;
	float IIPhysicsJoint.Motor_GetMaxSpringForce() => MotorDef.maxSpringForce;
	float IIPhysicsJoint.Motor_GetMaxSpringTorque() => MotorDef.maxSpringTorque;

	void IIPhysicsJoint.Wheel_EnableSuspension( bool flag ) => SetMotor( () => WheelDef.enableSuspensionSpring = flag );
	bool IIPhysicsJoint.Wheel_IsSuspensionEnabled() => WheelDef.enableSuspensionSpring;
	void IIPhysicsJoint.Wheel_SetSuspensionHertz( float hertz ) => SetMotor( () => WheelDef.suspensionHertz = hertz );
	float IIPhysicsJoint.Wheel_GetSuspensionHertz() => WheelDef.suspensionHertz;
	void IIPhysicsJoint.Wheel_SetSuspensionDampingRatio( float dampingRatio ) => SetMotor( () => WheelDef.suspensionDampingRatio = dampingRatio );
	float IIPhysicsJoint.Wheel_GetSuspensionDampingRatio() => WheelDef.suspensionDampingRatio;
	void IIPhysicsJoint.Wheel_EnableSuspensionLimit( bool flag ) => SetMotor( () => WheelDef.enableSuspensionLimit = flag );
	bool IIPhysicsJoint.Wheel_IsSuspensionLimitEnabled() => WheelDef.enableSuspensionLimit;
	float IIPhysicsJoint.Wheel_GetLowerSuspensionLimit() => WheelDef.lowerSuspensionLimit;
	float IIPhysicsJoint.Wheel_GetUpperSuspensionLimit() => WheelDef.upperSuspensionLimit;

	void IIPhysicsJoint.Wheel_SetSuspensionLimits( float lower, float upper ) => SetMotor( () =>
	{
		WheelDef.lowerSuspensionLimit = lower;
		WheelDef.upperSuspensionLimit = upper;
	} );

	void IIPhysicsJoint.Wheel_EnableSpinMotor( bool flag ) => SetMotor( () => WheelDef.enableSpinMotor = flag );
	bool IIPhysicsJoint.Wheel_IsSpinMotorEnabled() => WheelDef.enableSpinMotor;
	void IIPhysicsJoint.Wheel_SetSpinMotorSpeed( float speed ) => SetMotor( () => WheelDef.spinSpeed = speed );
	float IIPhysicsJoint.Wheel_GetSpinMotorSpeed() => WheelDef.spinSpeed;
	void IIPhysicsJoint.Wheel_SetMaxSpinTorque( float torque ) => SetMotor( () => WheelDef.maxSpinTorque = torque );
	float IIPhysicsJoint.Wheel_GetMaxSpinTorque() => WheelDef.maxSpinTorque;
	void IIPhysicsJoint.Wheel_EnableSteering( bool flag ) => SetMotor( () => WheelDef.enableSteering = flag );
	bool IIPhysicsJoint.Wheel_IsSteeringEnabled() => WheelDef.enableSteering;
	void IIPhysicsJoint.Wheel_SetSteeringHertz( float hertz ) => SetMotor( () => WheelDef.steeringHertz = hertz );
	float IIPhysicsJoint.Wheel_GetSteeringHertz() => WheelDef.steeringHertz;
	void IIPhysicsJoint.Wheel_SetSteeringDampingRatio( float dampingRatio ) => SetMotor( () => WheelDef.steeringDampingRatio = dampingRatio );
	float IIPhysicsJoint.Wheel_GetSteeringDampingRatio() => WheelDef.steeringDampingRatio;
	void IIPhysicsJoint.Wheel_SetMaxSteeringTorque( float torque ) => SetMotor( () => WheelDef.maxSteeringTorque = torque );
	float IIPhysicsJoint.Wheel_GetMaxSteeringTorque() => WheelDef.maxSteeringTorque;
	void IIPhysicsJoint.Wheel_EnableSteeringLimit( bool flag ) => SetMotor( () => WheelDef.enableSteeringLimit = flag );
	bool IIPhysicsJoint.Wheel_IsSteeringLimitEnabled() => WheelDef.enableSteeringLimit;
	float IIPhysicsJoint.Wheel_GetLowerSteeringLimit() => WheelDef.lowerSteeringLimit;
	float IIPhysicsJoint.Wheel_GetUpperSteeringLimit() => WheelDef.upperSteeringLimit;

	void IIPhysicsJoint.Wheel_SetSteeringLimits( float lowerRadians, float upperRadians ) => SetMotor( () =>
	{
		WheelDef.lowerSteeringLimit = lowerRadians;
		WheelDef.upperSteeringLimit = upperRadians;
	} );

	void IIPhysicsJoint.Wheel_SetTargetSteeringAngle( float radians ) => SetMotor( () => WheelDef.targetSteeringAngle = radians );
	float IIPhysicsJoint.Wheel_GetTargetSteeringAngle() => WheelDef.targetSteeringAngle;
	float IIPhysicsJoint.Wheel_GetSpinSpeed() => Shape == JointShape.Wheel ? Live( B3.b3WheelJoint_GetSpinSpeed, 0f ) : 0;
	float IIPhysicsJoint.Wheel_GetSpinTorque() => Shape == JointShape.Wheel ? Live( B3.b3WheelJoint_GetSpinTorque, 0f ) : 0;
	float IIPhysicsJoint.Wheel_GetSteeringAngle() => Shape == JointShape.Wheel ? Live( B3.b3WheelJoint_GetSteeringAngle, 0f ) : 0;
	float IIPhysicsJoint.Wheel_GetSteeringTorque() => Shape == JointShape.Wheel ? Live( B3.b3WheelJoint_GetSteeringTorque, 0f ) : 0;

	void IIPhysicsJoint.Parallel_SetHertz( float hertz ) => SetMotor( () => ParallelDef.hertz = hertz );
	float IIPhysicsJoint.Parallel_GetHertz() => ParallelDef.hertz;
	void IIPhysicsJoint.Parallel_SetDampingRatio( float dampingRatio ) => SetMotor( () => ParallelDef.dampingRatio = dampingRatio );
	float IIPhysicsJoint.Parallel_GetDampingRatio() => ParallelDef.dampingRatio;
	void IIPhysicsJoint.Parallel_SetMaxTorque( float maxTorque ) => SetMotor( () => ParallelDef.maxTorque = maxTorque );
	float IIPhysicsJoint.Parallel_GetMaxTorque() => ParallelDef.maxTorque;
}

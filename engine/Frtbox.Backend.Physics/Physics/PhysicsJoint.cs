using Frtbox.Box3D;
using JointKind = Sandbox.PhysicsJointType;

namespace Frtbox.Backend.Physics;

internal enum JointShape
{
	Weld,
	Distance,
	Revolute,
	Prismatic,
	Spherical,
	Motor,
	Wheel,
	Parallel,
	Filter,
}

internal enum JointDrive
{
	None,
	Friction,
	Spring,
	Motor,
}

// Box3D's frame conventions are native's; how each native maps follows upstream's 2D joint on Box2D (PhysicsJoint2d)
internal sealed partial class PhysicsJoint : NativeObject, IIPhysicsJoint
{
	internal readonly PhysicsWorld World;
	internal readonly JointKind Kind;
	internal readonly JointShape Shape;
	internal readonly string HandleType;
	internal PhysicsBody Body1, Body2;
	internal Transform Frame1, Frame2;
	internal bool CollisionEnabled;
	internal bool Removed;

	// Breaking: Box3D's force and torque thresholds (native's "max impulse")
	internal float MaxLinearImpulse = float.MaxValue, MaxAngularImpulse = float.MaxValue;

	// Limits: radians for a hinge, inches for a slider and a distance joint; degrees for a ball's swing and twist
	internal float MinLength, MaxLength;
	internal bool LimitEnabled;
	internal float SwingLimit;
	internal bool SwingLimitEnabled;
	internal float TwistMin, TwistMax;
	internal bool TwistLimitEnabled;

	internal JointDrive Drive;
	internal float Friction;
	internal float SpringTarget, SpringHertz, SpringDamping;
	internal Rotation SpringRotation = Rotation.Identity;
	internal float MotorSpeed, MotorMax;
	internal Vector3 MotorVelocity;

	internal Vector3 LinearSpring, AngularSpring;
	internal float MinForce = float.MinValue, MaxForce = float.MaxValue;
	internal bool ForceRangeSet;

	internal b3MotorJointDef MotorDef;

	internal b3WheelJointDef WheelDef;

	internal b3ParallelJointDef ParallelDef;

	internal b3JointId B3Joint;
	internal bool B3Created;
	internal int B3Slot;

	protected override string ManagedHandleType => HandleType;

	public PhysicsJoint( PhysicsWorld world, JointKind kind, JointShape shape, string handleType, PhysicsBody a, PhysicsBody b, Transform frame1, Transform frame2 )
	{
		World = world;
		Kind = kind;
		Shape = shape;
		HandleType = handleType;
		Body1 = a;
		Body2 = b;
		Frame1 = frame1.WithScale( 1 );
		Frame2 = frame2.WithScale( 1 );
		CollisionEnabled = false;

		// Box3D's own defaults answer the getters until something is set
		if ( Box3DRuntime.Ensure() )
		{
			MotorDef = B3.b3DefaultMotorJointDef();
			WheelDef = B3.b3DefaultWheelJointDef();
			ParallelDef = B3.b3DefaultParallelJointDef();
		}
	}

	internal void Changed()
	{
		World.JointChanged( this );
		Body1?.WakeForChange();
		Body2?.WakeForChange();
	}

	internal float HingeAngle()
	{
		if ( Body1 is null || Body2 is null ) return 0;
		var a = Body1.Rotation * Frame1.Rotation;
		var b = Body2.Rotation * Frame2.Rotation;
		var q = (a.Inverse * b)._quat;
		var angle = 2 * MathF.Atan2( q.Z, q.W );
		if ( angle > MathF.PI ) angle -= 2 * MathF.PI;
		if ( angle < -MathF.PI ) angle += 2 * MathF.PI;
		return angle;
	}

	internal void ForgetNative()
	{
		B3Created = false;
		B3Joint = default;
		B3Slot = 0;
	}

	protected override void OnFree()
	{
		World.JointFreed( this );
		base.OnFree();
	}
}

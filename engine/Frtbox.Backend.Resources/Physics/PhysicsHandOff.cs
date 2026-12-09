using System;
using System.Linq;
using Frtbox.Backend.Physics;
using Sandbox;

namespace Frtbox.Backend.Resources;

internal static class PhysicsHandOff
{
	public static PhysicsAggregateDescription Describe( PhysicsData data )
	{
		var d = new PhysicsAggregateDescription();
		foreach ( var part in data.Parts )
		{
			var p = new PhysicsAggregateDescription.Part
			{
				Name = part.Bone,
				Transform = part.BindPose,
				Mass = part.Mass,
				LinearDamping = part.LinearDamping,
				AngularDamping = part.AngularDamping,
				InertiaScale = part.InertiaScale,
			};

			foreach ( var s in part.Shapes )
			{
				var surface = s.Surface >= 0 && s.Surface < data.Surfaces.Count ? data.Surfaces[s.Surface] : "default";
				var tags = s.Attribute >= 0 && s.Attribute < data.Attributes.Count ? data.Attributes[s.Attribute] : [];
				p.Shapes.Add( s.Kind switch
				{
					PhysicsShapeKind.Sphere => new PhysicsAggregateDescription.Shape { Kind = PhysicsAggregateDescription.ShapeKind.Sphere, A = s.Point0, Radius = s.Radius, Surface = surface, Tags = tags },
					PhysicsShapeKind.Capsule => new PhysicsAggregateDescription.Shape { Kind = PhysicsAggregateDescription.ShapeKind.Capsule, A = s.Point0, B = s.Point1, Radius = s.Radius, Surface = surface, Tags = tags },
					PhysicsShapeKind.Hull => new PhysicsAggregateDescription.Shape { Kind = PhysicsAggregateDescription.ShapeKind.Hull, Points = s.Points, Surface = surface, Tags = tags },
					_ => new PhysicsAggregateDescription.Shape
					{
						Kind = PhysicsAggregateDescription.ShapeKind.Mesh,
						Points = s.Points,
						Triangles = s.Indices,
						TriangleMaterials = s.TriangleSurfaces.Length > 0 ? s.TriangleSurfaces : null,
						Surfaces = s.TriangleSurfaces.Length > 0 ? [.. data.Surfaces] : null,
						Surface = surface,
						Tags = tags,
					},
				} );
			}
			d.Parts.Add( p );
		}

		foreach ( var j in data.Joints )
		{
			var kind = (Sandbox.PhysicsJointType)j.Type switch
			{
				Sandbox.PhysicsJointType.REVOLUTE_JOINT => PhysicsAggregateDescription.JointKind.Hinge,
				Sandbox.PhysicsJointType.PRISMATIC_JOINT => PhysicsAggregateDescription.JointKind.Slider,
				Sandbox.PhysicsJointType.SPHERICAL_JOINT or Sandbox.PhysicsJointType.CONICAL_JOINT or Sandbox.PhysicsJointType.QUAT_ORTHOTWIST_JOINT => PhysicsAggregateDescription.JointKind.BallSocket,
				Sandbox.PhysicsJointType.FILTER_JOINT => PhysicsAggregateDescription.JointKind.Filter,
				_ => PhysicsAggregateDescription.JointKind.Fixed,
			};
			var joint = new PhysicsAggregateDescription.Joint
			{
				Kind = kind,
				Body1 = j.Body1,
				Body2 = j.Body2,
				Frame1 = j.Frame1,
				Frame2 = j.Frame2,
				EnableCollision = j.EnableCollision,
				Friction = j.Friction,
				LinearMotor = j.LinearMotor,
				AngularMotor = j.AngularMotor,
				LinearTargetVelocity = j.LinearTargetVelocity,
				AngularTargetVelocity = j.AngularTargetVelocity,
				MaxForce = j.MaxForce,
				MaxTorque = j.MaxTorque,
				LinearSpring = j.LinearSpring,
				AngularSpring = j.AngularSpring,
				LinearMotorIsSpring = j.LinearMotorIsSpring,
				AngularMotorIsSpring = j.AngularMotorIsSpring,
				LinearTargetPosition = j.LinearTargetPosition,
				AngularTargetAngle = j.AngularTargetAngle.RadianToDegree(),
				AngularTargetRotation = j.AngularTargetRotation,
			};
			switch ( kind )
			{
				case PhysicsAggregateDescription.JointKind.Hinge:
					joint.EnableLimit = j.EnableTwistLimit;
					(joint.Min, joint.Max) = (j.Twist.Min.RadianToDegree(), j.Twist.Max.RadianToDegree());
					break;
				case PhysicsAggregateDescription.JointKind.Slider:
					joint.EnableLimit = j.EnableLinearLimit;
					(joint.Min, joint.Max) = j.Linear;
					break;
				case PhysicsAggregateDescription.JointKind.BallSocket:
					joint.EnableLimit = j.EnableSwingLimit || j.EnableTwistLimit;
					joint.Swing = j.Swing.Max.RadianToDegree();
					(joint.TwistMin, joint.TwistMax) = (j.Twist.Min.RadianToDegree(), j.Twist.Max.RadianToDegree());
					break;
			}
			d.Joints.Add( joint );
		}
		return d;
	}
}

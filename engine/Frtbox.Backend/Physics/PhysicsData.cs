using System;
using System.Collections.Generic;

namespace Frtbox.Backend.Physics;

// Here so that resources code in this assembly or in a module can implement it for the physics module. All in s&box units.

internal interface IHullSource
{
	ReadOnlySpan<Vector3> Points { get; }

	// One object for every placement of a model's hull: physics computes and keeps one hull per identity
	object Identity => this;
}

internal interface IMeshSource
{
	ReadOnlySpan<Vector3> Vertices { get; }
	ReadOnlySpan<int> Triangles { get; }
	ReadOnlySpan<byte> Materials { get; }

	// One object for every placement of a model's mesh: physics keeps one Box3D mesh per identity (and orientation)
	object Identity => this;
}

internal sealed class PhysicsAggregateDescription
{
	public readonly List<Part> Parts = [];
	public readonly List<Joint> Joints = [];

	public sealed class Part
	{
		public string Name = "";
		public Transform Transform = global::Transform.Zero;
		// 0 computes it from the shapes and their surfaces' density
		public float Mass;
		public float LinearDamping;
		public float AngularDamping;
		public float InertiaScale = 1;
		public string Surface;
		public readonly List<Shape> Shapes = [];
	}

	public enum ShapeKind { Sphere, Capsule, Box, Hull, Mesh }

	public sealed class Shape
	{
		public ShapeKind Kind;
		public Vector3 A, B;
		public float Radius;
		public Transform Local = global::Transform.Zero;
		public Vector3 Extents;
		public Vector3[] Points = [];
		// Counter-clockwise from the front
		public int[] Triangles = [];
		public byte[] TriangleMaterials;
		public string Surface;
		public string[] Surfaces;
		public string[] Tags = [];
	}

	public enum JointKind { Fixed, Hinge, BallSocket, Slider, Filter }

	public sealed class Joint
	{
		public JointKind Kind;
		public int Body1, Body2;
		// Z is the hinge and slider axis
		public Transform Frame1 = global::Transform.Zero, Frame2 = global::Transform.Zero;
		public bool EnableCollision;
		public bool EnableLimit;
		// Hinge: degrees. Slider: inches.
		public float Min, Max;
		public float Swing, TwistMin, TwistMax;
		public float Friction;
		// Hinge: degrees per second about Z; slider: inches per second along Z; ball-socket: the angular velocity vector
		public bool LinearMotor, AngularMotor;
		public Vector3 LinearTargetVelocity, AngularTargetVelocity;
		public float MaxForce, MaxTorque;
		// Frequency (Hz), damping ratio and strength
		public Vector3 LinearSpring, AngularSpring;
		// Targets: slider position (inches), hinge angle (degrees), ball-socket rotation
		public bool LinearMotorIsSpring, AngularMotorIsSpring;
		public float LinearTargetPosition, AngularTargetAngle;
		public Rotation AngularTargetRotation = Rotation.Identity;
	}
}

internal interface IAggregateSource
{
	PhysicsAggregateDescription Physics { get; }
}

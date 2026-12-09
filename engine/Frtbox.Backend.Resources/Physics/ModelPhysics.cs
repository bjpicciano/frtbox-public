using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Frtbox.Import.Models;
using Sandbox;
using N = System.Numerics;

namespace Frtbox.Backend.Resources;

// Boxes and cylinders become hulls of their corners, as native's hull builder made them.
internal static class ModelPhysics
{
	public static PhysicsData Build( string name, Guid guid, ModelData data )
	{
		var surfaces = new List<string>();
		var attributes = new List<string[]>();
		var attributeKeys = new List<string>();

		int Surface( string s )
		{
			s = string.IsNullOrWhiteSpace( s ) ? "default" : s;
			var i = surfaces.FindIndex( x => string.Equals( x, s, StringComparison.OrdinalIgnoreCase ) );
			if ( i < 0 ) { i = surfaces.Count; surfaces.Add( s ); }
			return i;
		}

		int Attribute( string tags )
		{
			tags = string.IsNullOrWhiteSpace( tags ) ? "solid" : tags.Trim();
			var i = attributeKeys.FindIndex( x => string.Equals( x, tags, StringComparison.OrdinalIgnoreCase ) );
			if ( i < 0 )
			{
				i = attributeKeys.Count;
				attributeKeys.Add( tags );
				attributes.Add( tags.Split( [' ', ','], StringSplitOptions.RemoveEmptyEntries ) );
			}
			return i;
		}

		var bones = data.Collision.Select( c => c.ParentBone ?? "" ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
		bool hasBones = bones.Any( b => b.Length > 0 && data.Bones.Any( x => string.Equals( x.Name, b, StringComparison.OrdinalIgnoreCase ) ) );
		var parts = new List<PhysicsPart>();
		var byBone = new Dictionary<string, (PhysicsPart Part, N.Matrix4x4 ToPart)>( StringComparer.OrdinalIgnoreCase );

		(PhysicsPart Part, N.Matrix4x4 ToPart) PartFor( string bone )
		{
			bone ??= "";
			var b = hasBones ? data.Bones.FindIndex( x => string.Equals( x.Name, bone, StringComparison.OrdinalIgnoreCase ) ) : -1;
			if ( hasBones && b < 0 && data.Bones.Count > 0 ) b = 0;
			var key = b >= 0 ? data.Bones[b].Name : "";
			if ( byBone.TryGetValue( key, out var found ) ) return found;

			var bind = b >= 0 ? data.Bones[b].BindPose : N.Matrix4x4.Identity;
			N.Matrix4x4.Invert( bind, out var toPart );
			var part = new PhysicsPart { Bone = key, BindPose = ToTransform( bind ) };
			parts.Add( part );
			return byBone[key] = (part, toPart);
		}

		foreach ( var shape in data.Collision )
		{
			var (part, toPart) = PartFor( shape.ParentBone );
			Vector3 P( N.Vector3 v ) { var t = N.Vector3.Transform( v, toPart ); return new Vector3( t.X, t.Y, t.Z ); }
			var surface = Surface( shape.SurfaceProperty );
			var attribute = Attribute( shape.CollisionTags );

			switch ( shape.Kind )
			{
				case CollisionShapeKind.Sphere:
					part.Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Sphere, Point0 = P( shape.Point0 ), Radius = shape.Radius, Surface = surface, Attribute = attribute } );
					break;

				case CollisionShapeKind.Capsule:
					part.Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Capsule, Point0 = P( shape.Point0 ), Point1 = P( shape.Point1 ), Radius = shape.Radius, Surface = surface, Attribute = attribute } );
					break;

				case CollisionShapeKind.Box:
					{
						var h = shape.Size / 2;
						var corners = new List<Vector3>( 8 );
						for ( int i = 0; i < 8; i++ )
						{
							var local = new N.Vector3( (i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z );
							corners.Add( P( N.Vector3.Transform( local, shape.Transform ) ) );
						}
						part.Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Hull, Points = [.. corners], Surface = surface, Attribute = attribute } );
						break;
					}

				case CollisionShapeKind.Cylinder:
					part.Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Hull, Points = [.. Cylinder( shape.Point0, shape.Point1, shape.Radius ).Select( P )], Surface = surface, Attribute = attribute } );
					break;

				case CollisionShapeKind.Hull:
					if ( shape.Points.Length >= 4 )
						part.Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Hull, Points = [.. shape.Points.Select( P )], Surface = surface, Attribute = attribute } );
					break;

				case CollisionShapeKind.Mesh:
					if ( shape.Indices.Length >= 3 )
						part.Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Mesh, Points = [.. shape.Points.Select( P )], Indices = shape.Indices, Surface = surface, Attribute = attribute } );
					break;
			}
		}

		return new PhysicsData( name, parts, surfaces, attributes, hasBones, Joints( data, parts ) ) { Guid = guid };
	}

	// Limits in radians, as native keeps them.
	static List<PhysicsJoint> Joints( ModelData data, List<PhysicsPart> parts )
	{
		var joints = new List<PhysicsJoint>();
		foreach ( var j in data.Joints )
		{
			var a = parts.FindIndex( p => string.Equals( p.Bone, j.ParentBone, StringComparison.OrdinalIgnoreCase ) );
			var b = parts.FindIndex( p => string.Equals( p.Bone, j.ChildBone, StringComparison.OrdinalIgnoreCase ) );
			if ( a < 0 || b < 0 || a == b ) continue;

			var frame = ToTransform( j.Frame );
			var joint = new PhysicsJoint();
			IVPhysXJoint_t f = joint;
			f.m_nType = (ushort)(j.Kind switch
			{
				ModelJointKind.Hinge => Sandbox.PhysicsJointType.REVOLUTE_JOINT,
				ModelJointKind.Ball => Sandbox.PhysicsJointType.SPHERICAL_JOINT,
				_ => Sandbox.PhysicsJointType.WELD_JOINT,
			});
			f.m_nBody1 = (ushort)a;
			f.m_nBody2 = (ushort)b;
			f.m_Frame1 = parts[a].BindPose.ToLocal( frame );
			f.m_Frame2 = parts[b].BindPose.ToLocal( frame );
			f.m_bEnableCollision = j.EnableCollision;
			f.m_bEnableSwingLimit = j.Kind == ModelJointKind.Ball;
			f.m_bEnableTwistLimit = j.Kind is ModelJointKind.Ball or ModelJointKind.Hinge;
			f.SetSwingLimitMin( 0 );
			f.SetSwingLimitMax( j.Swing.DegreeToRadian() );
			f.SetTwistLimitMin( j.TwistMin.DegreeToRadian() );
			f.SetTwistLimitMax( j.TwistMax.DegreeToRadian() );
			joints.Add( joint );
		}

		return joints;
	}

	static IEnumerable<N.Vector3> Cylinder( N.Vector3 a, N.Vector3 b, float radius )
	{
		var axis = b - a;
		if ( axis.LengthSquared() < 1e-12f ) axis = N.Vector3.UnitZ;
		axis = N.Vector3.Normalize( axis );
		var side = MathF.Abs( axis.Z ) < 0.9f ? N.Vector3.Normalize( N.Vector3.Cross( axis, N.Vector3.UnitZ ) ) : N.Vector3.Normalize( N.Vector3.Cross( axis, N.Vector3.UnitX ) );
		var up = N.Vector3.Cross( axis, side );
		for ( int i = 0; i < 16; i++ )
		{
			var t = i * MathF.Tau / 16;
			var offset = (side * MathF.Cos( t ) + up * MathF.Sin( t )) * radius;
			yield return a + offset;
			yield return b + offset;
		}
	}

	internal static Transform ToTransform( N.Matrix4x4 m )
	{
		if ( !N.Matrix4x4.Decompose( m, out var scale, out var rotation, out var translation ) )
			return new Transform( new Vector3( m.M41, m.M42, m.M43 ) );
		return new Transform( new Vector3( translation.X, translation.Y, translation.Z ), new Rotation( rotation.X, rotation.Y, rotation.Z, rotation.W ), (scale.X + scale.Y + scale.Z) / 3 );
	}
}

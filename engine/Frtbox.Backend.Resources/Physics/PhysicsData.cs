using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Physics;
using Sandbox;

namespace Frtbox.Backend.Resources;

internal enum PhysicsShapeKind
{
	Sphere,
	Capsule,
	Hull,
	Mesh,
}

internal sealed class PhysicsShape
{
	public PhysicsShapeKind Kind { get; init; }
	public Vector3 Point0 { get; init; }
	public Vector3 Point1 { get; init; }
	public float Radius { get; init; }
	public Vector3[] Points { get; init; } = [];
	public int[] Indices { get; init; } = [];
	public byte[] TriangleSurfaces { get; init; } = [];
	public int Surface { get; init; }
	public int Attribute { get; init; }

	public PhysicsShape With( int surface ) => new()
	{
		Kind = Kind,
		Point0 = Point0,
		Point1 = Point1,
		Radius = Radius,
		Points = Points,
		Indices = Indices,
		TriangleSurfaces = TriangleSurfaces,
		Surface = surface,
		Attribute = Attribute,
	};

	public BBox Bounds => Kind switch
	{
		PhysicsShapeKind.Sphere => new BBox( Point0 - Radius, Point0 + Radius ),
		PhysicsShapeKind.Capsule => new BBox( Point0, Point0 ).AddBBox( new BBox( Point1, Point1 ) ).Grow( Radius ),
		_ => Points.Length == 0 ? default : BBox.FromPoints( Points ),
	};

	ConvexHull hull;
	List<(int, int)> hullEdges;

	public ConvexHull Hull => hull ??= ConvexHull.Build( Points );
	public List<(int, int)> HullEdges => hullEdges ??= Hull.Edges();

	// Line pairs of a capsule's outline (a sphere's, where the ends meet): a ring at each end, the arcs over each end in two planes and the sides between them
	public void Outline( ICUtlVectorVector vertices, ICUtlVectorUInt32 indices )
	{
		if ( vertices is not Core.UtlVectorVector points || indices is not Core.UtlVectorUInt32 pairs ) return;
		const int Segments = 24;
		var axis = Point1 - Point0;
		var length = Kind == PhysicsShapeKind.Capsule ? axis.Length : 0;
		var rotation = length > 1e-5f ? Rotation.FromToRotation( Vector3.Up, axis / length ) : Rotation.Identity;
		Vector3 bottom = Point0, top = length > 1e-5f ? Point1 : Point0;

		void Arc( Vector3 center, Vector3 x, Vector3 y, int from, int count )
		{
			for ( int i = 0; i < count; i++ )
			{
				for ( int k = 0; k < 2; k++ )
				{
					var angle = MathF.PI * 2 * (from + i + k) / Segments;
					pairs.Items.Add( (uint)points.Items.Count );
					points.Items.Add( center + rotation * ((x * MathF.Cos( angle ) + y * MathF.Sin( angle )) * Radius) );
				}
			}
		}

		Arc( top, Vector3.Forward, Vector3.Left, 0, Segments );
		if ( top != bottom ) Arc( bottom, Vector3.Forward, Vector3.Left, 0, Segments );
		foreach ( var side in new[] { Vector3.Forward, Vector3.Left } )
		{
			Arc( top, side, Vector3.Up, 0, Segments / 2 );
			Arc( bottom, side, Vector3.Up, Segments / 2, Segments / 2 );
			if ( top == bottom ) continue;
			foreach ( var sign in new[] { 1f, -1f } )
			{
				foreach ( var end in new[] { top, bottom } )
				{
					pairs.Items.Add( (uint)points.Items.Count );
					points.Items.Add( end + rotation * (side * sign * Radius) );
				}
			}
		}
	}
}

internal sealed class PhysicsJoint : Fields.VPhysXJoint_t, IVPhysXJoint_t
{
	float linearMin, linearMax, swingMin, swingMax, twistMin, twistMax;

	public ushort Type => m_nType;
	public ushort Body1 => m_nBody1;
	public ushort Body2 => m_nBody2;
	public bool EnableCollision => m_bEnableCollision;
	public bool EnableLinearLimit => m_bEnableLinearLimit;
	public bool EnableSwingLimit => m_bEnableSwingLimit;
	public bool EnableTwistLimit => m_bEnableTwistLimit;
	public Transform Frame1 => m_Frame1;
	public Transform Frame2 => m_Frame2;
	public float Friction => m_bOverrideFriction ? m_flFriction : 0;
	public (float Min, float Max) Linear => (linearMin, linearMax);
	public (float Min, float Max) Swing => (swingMin, swingMax);
	public (float Min, float Max) Twist => (twistMin, twistMax);
	public bool LinearMotor => m_bEnableLinearMotor;
	public bool AngularMotor => m_bEnableAngularMotor;
	public Vector3 LinearTargetVelocity => m_vLinearTargetVelocity;
	public Vector3 AngularTargetVelocity => m_vAngularTargetVelocity;
	public float MaxForce => m_flMaxForce;
	public float MaxTorque => m_flMaxTorque;
	public Vector3 LinearSpring => new( m_flLinearFrequency, m_flLinearDampingRatio, m_flLinearStrength );
	public Vector3 AngularSpring => new( m_flAngularFrequency, m_flAngularDampingRatio, m_flAngularStrength );
	public bool LinearMotorIsSpring => m_bLinearMotorIsSpring;
	public bool AngularMotorIsSpring => m_bAngularMotorIsSpring;
	public float LinearTargetPosition => m_flLinearTargetPosition;
	public float AngularTargetAngle => m_flAngularTargetAngle;
	public Rotation AngularTargetRotation => m_qAngularTargetRotation;

	float IVPhysXJoint_t.GetLinearLimitMin() => linearMin;
	float IVPhysXJoint_t.GetLinearLimitMax() => linearMax;
	float IVPhysXJoint_t.GetSwingLimitMin() => swingMin;
	float IVPhysXJoint_t.GetSwingLimitMax() => swingMax;
	float IVPhysXJoint_t.GetTwistLimitMin() => twistMin;
	float IVPhysXJoint_t.GetTwistLimitMax() => twistMax;
	void IVPhysXJoint_t.SetLinearLimitMin( float value ) => linearMin = value;
	void IVPhysXJoint_t.SetLinearLimitMax( float value ) => linearMax = value;
	void IVPhysXJoint_t.SetSwingLimitMin( float value ) => swingMin = value;
	void IVPhysXJoint_t.SetSwingLimitMax( float value ) => swingMax = value;
	void IVPhysXJoint_t.SetTwistLimitMin( float value ) => twistMin = value;
	void IVPhysXJoint_t.SetTwistLimitMax( float value ) => twistMax = value;
}

internal sealed class PhysicsPart
{
	public string Bone { get; init; } = "";
	public Transform BindPose { get; init; } = Transform.Zero;
	public float Mass { get; set; }
	public float InertiaScale { get; set; } = 1;
	public float LinearDamping { get; set; }
	public float AngularDamping { get; set; }
	public float GravityScale { get; set; } = 1;
	public bool OverrideMassCenter { get; set; }
	public Vector3 MassCenter { get; set; }
	public List<PhysicsShape> Shapes { get; } = [];
}

internal sealed class PhysicsData : NativeResource, ICPhysicsData, IAggregateSource
{
	readonly List<string> surfaces;
	readonly List<string[]> attributes;
	readonly SurfaceProperty[] surfaceObjects;

	public PhysicsData( string name, IReadOnlyList<PhysicsPart> parts, IReadOnlyList<string> surfaceNames, IReadOnlyList<string[]> attributeTags, bool hasBones, IReadOnlyList<PhysicsJoint> joints = null )
	{
		Name = name ?? "";
		Parts = parts;
		Joints = joints ?? [];
		HasBones = hasBones;
		surfaces = surfaceNames.Count > 0 ? [.. surfaceNames] : ["default"];
		attributes = attributeTags.Count > 0 ? [.. attributeTags] : [["solid"]];
		surfaceObjects = surfaces.Select( ( n, i ) => new SurfaceProperty( n, i ) ).ToArray();

		BBox? all = null;
		foreach ( var part in parts )
			foreach ( var shape in part.Shapes )
			{
				var b = shape.Bounds.Transform( part.BindPose );
				all = all is { } a ? a.AddBBox( b ) : b;
			}
		Bounds = all ?? default;
	}

	public string Name { get; }

	public IReadOnlyList<PhysicsPart> Parts { get; }

	public IReadOnlyList<PhysicsJoint> Joints { get; }

	public bool HasBones { get; }

	public IReadOnlyList<string> Surfaces => surfaces;

	public IReadOnlyList<string[]> Attributes => attributes;

	public BBox Bounds { get; }

	public Guid Guid { get; init; }

	Guid INativeResource.ResourceGuid => Guid;

	PhysicsAggregateDescription aggregate;

	public PhysicsAggregateDescription Aggregate => aggregate ??= PhysicsHandOff.Describe( this );

	PhysicsAggregateDescription IAggregateSource.Physics => Aggregate;

	ushort ICPhysicsData.m_nFlags { get; set; }

	string ICPhysicsData.GetResourceName() => Name;
	uint ICPhysicsData.GetChecksum() => (uint)Name.GetHashCode( StringComparison.OrdinalIgnoreCase );
	int ICPhysicsData.GetBoneCount() => HasBones ? Parts.Count : 0;
	string ICPhysicsData.GetBoneName( int nBoneIndex ) => HasBones && nBoneIndex >= 0 && nBoneIndex < Parts.Count ? Parts[nBoneIndex].Bone : "";
	int ICPhysicsData.GetPartCount() => Parts.Count;
	uint ICPhysicsData.GetBoneHash( int i ) => HasBones && i >= 0 && i < Parts.Count ? new StringToken( Parts[i].Bone ).Value : 0;
	Transform ICPhysicsData.GetBindPose( int index ) => index >= 0 && index < Parts.Count ? Parts[index].BindPose : Transform.Zero;
	IVPhysXBodyPart_t ICPhysicsData.GetPart( int index ) => index >= 0 && index < Parts.Count ? new BodyPart( Parts[index] ) : null;
	ICPhysSurfaceProperties ICPhysicsData.GetSurfaceProperties( int index ) => index >= 0 && index < surfaceObjects.Length ? surfaceObjects[index] : null;
	int ICPhysicsData.GetSurfacePropertiesCount() => surfaces.Count;
	int ICPhysicsData.GetCollisionAttributeCount() => attributes.Count;
	string ICPhysicsData.GetTag( int nAttribute, int nIndex ) => nAttribute >= 0 && nAttribute < attributes.Count && nIndex >= 0 && nIndex < attributes[nAttribute].Length ? attributes[nAttribute][nIndex] : null;
	int ICPhysicsData.GetTagCount( int nAttribute ) => nAttribute >= 0 && nAttribute < attributes.Count ? attributes[nAttribute].Length : 0;
	int ICPhysicsData.GetJointCount() => Joints.Count;
	IVPhysXJoint_t ICPhysicsData.GetJoint( int index ) => index >= 0 && index < Joints.Count ? Joints[index] : null;

	sealed class SurfaceProperty( string name, int index ) : NativeObject, ICPhysSurfaceProperties
	{
		string ICPhysSurfaceProperties.m_name { get => name; set { } }
		uint ICPhysSurfaceProperties.m_nameHash { get => new StringToken( name ).Value; set { } }
		uint ICPhysSurfaceProperties.m_baseNameHash { get => new StringToken( "default" ).Value; set { } }
		int ICPhysSurfaceProperties.m_nIndex { get => index; set { } }
		int ICPhysSurfaceProperties.m_nBaseIndex { get => 0; set { } }
		string ICPhysSurfaceProperties.m_description { get => ""; set { } }
	}

	sealed class BodyPart( PhysicsPart part ) : NativeObject, IVPhysXBodyPart_t
	{
		IEnumerable<PhysicsShape> Of( PhysicsShapeKind kind ) => part.Shapes.Where( s => s.Kind == kind );
		PhysicsShape At( PhysicsShapeKind kind, int index ) => Of( kind ).ElementAtOrDefault( index );

		int IVPhysXBodyPart_t.GetSphereCount() => Of( PhysicsShapeKind.Sphere ).Count();
		IRnSphereDesc_t IVPhysXBodyPart_t.GetSphere( int index ) => At( PhysicsShapeKind.Sphere, index ) is { } s ? new SphereDesc( s ) : null;
		int IVPhysXBodyPart_t.GetCapsuleCount() => Of( PhysicsShapeKind.Capsule ).Count();
		IRnCapsuleDesc_t IVPhysXBodyPart_t.GetCapsule( int index ) => At( PhysicsShapeKind.Capsule, index ) is { } s ? new CapsuleDesc( s ) : null;
		int IVPhysXBodyPart_t.GetHullCount() => Of( PhysicsShapeKind.Hull ).Count();
		IRnHullDesc_t IVPhysXBodyPart_t.GetHull( int index ) => At( PhysicsShapeKind.Hull, index ) is { } s ? new HullDesc( s ) : null;
		int IVPhysXBodyPart_t.GetMeshCount() => Of( PhysicsShapeKind.Mesh ).Count();
		IRnMeshDesc_t IVPhysXBodyPart_t.GetMesh( int index ) => At( PhysicsShapeKind.Mesh, index ) is { } s ? new MeshDesc( s ) : null;
		int IVPhysXBodyPart_t.GetCollisionAttributeCount() => part.Shapes.Select( s => s.Attribute ).Distinct().Count();
		ushort IVPhysXBodyPart_t.GetCollisionAttributeIndex( int index ) => (ushort)part.Shapes.Select( s => s.Attribute ).Distinct().ElementAtOrDefault( index );

		uint IVPhysXBodyPart_t.m_nFlags { get => 0; set { } }
		float IVPhysXBodyPart_t.m_flMass { get => part.Mass; set => part.Mass = value; }
		ushort IVPhysXBodyPart_t.m_nCollisionAttributeIndex { get => (ushort)(part.Shapes.FirstOrDefault()?.Attribute ?? 0); set { } }
		float IVPhysXBodyPart_t.m_flInertiaScale { get => part.InertiaScale; set => part.InertiaScale = value; }
		float IVPhysXBodyPart_t.m_flLinearDamping { get => part.LinearDamping; set => part.LinearDamping = value; }
		float IVPhysXBodyPart_t.m_flAngularDamping { get => part.AngularDamping; set => part.AngularDamping = value; }
		float IVPhysXBodyPart_t.m_flGravityScale { get => part.GravityScale; set => part.GravityScale = value; }
		bool IVPhysXBodyPart_t.m_bOverrideMassCenter { get => part.OverrideMassCenter; set => part.OverrideMassCenter = value; }
		Vector3 IVPhysXBodyPart_t.m_vMassCenterOverride { get => part.MassCenter; set => part.MassCenter = value; }
	}

	sealed class SphereDesc( PhysicsShape s ) : NativeObject, IRnSphereDesc_t
	{
		void IRnSphereDesc_t.GetOutline( ICUtlVectorVector vertices, ICUtlVectorUInt32 indices ) => s.Outline( vertices, indices );
		Sphere IRnSphereDesc_t.m_Sphere { get => new( s.Point0, s.Radius ); set { } }
		uint IRnSphereDesc_t.m_nCollisionAttributeIndex { get => (uint)s.Attribute; set { } }
		uint IRnSphereDesc_t.m_nSurfacePropertyIndex { get => (uint)s.Surface; set { } }
	}

	sealed class CapsuleDesc( PhysicsShape s ) : NativeObject, IRnCapsuleDesc_t
	{
		void IRnCapsuleDesc_t.GetOutline( ICUtlVectorVector vertices, ICUtlVectorUInt32 indices ) => s.Outline( vertices, indices );
		Capsule IRnCapsuleDesc_t.m_Capsule { get => new( s.Point0, s.Point1, s.Radius ); set { } }
		uint IRnCapsuleDesc_t.m_nCollisionAttributeIndex { get => (uint)s.Attribute; set { } }
		uint IRnCapsuleDesc_t.m_nSurfacePropertyIndex { get => (uint)s.Surface; set { } }
	}

	sealed class HullDesc( PhysicsShape s ) : NativeObject, IRnHullDesc_t
	{
		IRnHull_t IRnHullDesc_t.GetHull() => new Hull( s );
		uint IRnHullDesc_t.m_nCollisionAttributeIndex { get => (uint)s.Attribute; set { } }
		uint IRnHullDesc_t.m_nSurfacePropertyIndex { get => (uint)s.Surface; set { } }
	}

	sealed class Hull( PhysicsShape s ) : NativeObject, IRnHull_t, IHullSource
	{
		ReadOnlySpan<Vector3> IHullSource.Points => s.Points;
		object IHullSource.Identity => s;
		// Fewer than four points, or flat: no hull, and the points as they are
		Vector3[] Vertices => s.Hull.IsValid ? s.Hull.Vertices : s.Points;
		int IRnHull_t.GetVertexCount() => Vertices.Length;
		Vector3 IRnHull_t.GetVertex( int nVertex ) => (uint)nVertex < (uint)Vertices.Length ? Vertices[nVertex] : default;
		int IRnHull_t.GetEdgeCount() => s.HullEdges.Count;
		void IRnHull_t.GetEdgeVertex( int edge, out Vector3 a, out Vector3 b )
		{
			a = b = default;
			if ( (uint)edge >= (uint)s.HullEdges.Count ) return;
			a = Vertices[s.HullEdges[edge].Item1];
			b = Vertices[s.HullEdges[edge].Item2];
		}
		float IRnHull_t.GetVolume() => s.Hull.Volume();
		Vector3 IRnHull_t.GetMassCenter() => s.Hull.Centroid();
		Vector3 IRnHull_t.GetCentroid() => s.Hull.Centroid();
		float IRnHull_t.GetSurfaceArea() => s.Hull.SurfaceArea();
		int IRnHull_t.GetMemory() => s.Points.Length * 12;
		BBox IRnHull_t.GetBbox() => s.Bounds;
	}

	sealed class MeshDesc( PhysicsShape s ) : NativeObject, IRnMeshDesc_t
	{
		IRnMesh_t IRnMeshDesc_t.GetMesh() => new Mesh( s );
		uint IRnMeshDesc_t.m_nCollisionAttributeIndex { get => (uint)s.Attribute; set { } }
		uint IRnMeshDesc_t.m_nSurfacePropertyIndex { get => (uint)s.Surface; set { } }
	}

	sealed class Mesh( PhysicsShape s ) : NativeObject, IRnMesh_t, IMeshSource
	{
		ReadOnlySpan<Vector3> IMeshSource.Vertices => s.Points;
		ReadOnlySpan<int> IMeshSource.Triangles => s.Indices;
		object IMeshSource.Identity => s;
		ReadOnlySpan<byte> IMeshSource.Materials => s.TriangleSurfaces;
		int IRnMesh_t.GetTriangleCount() => s.Indices.Length / 3;
		int IRnMesh_t.GetVertexCount() => s.Points.Length;
		Vector3 IRnMesh_t.GetVertex( int index ) => index >= 0 && index < s.Points.Length ? s.Points[index] : default;
		int IRnMesh_t.GetHeight() => 0;
		int IRnMesh_t.GetMemory() => s.Points.Length * 12 + s.Indices.Length * 4;
		BBox IRnMesh_t.GetBbox() => s.Bounds;
		int IRnMesh_t.GetMaterialCount() => s.TriangleSurfaces.Length;
		int IRnMesh_t.GetTriangleMaterial( int triangle ) => triangle >= 0 && triangle < s.TriangleSurfaces.Length ? s.TriangleSurfaces[triangle] : 0;

		void IRnMesh_t.GetTriangleIndices( int triangle, out int a, out int b, out int c )
		{
			a = b = c = 0;
			if ( triangle < 0 || triangle * 3 + 2 >= s.Indices.Length ) return;
			a = s.Indices[triangle * 3];
			b = s.Indices[triangle * 3 + 1];
			c = s.Indices[triangle * 3 + 2];
		}

		void IRnMesh_t.GetTriangle( int triangle, out Vector3 a, out Vector3 b, out Vector3 c )
		{
			((IRnMesh_t)this).GetTriangleIndices( triangle, out var i, out var j, out var k );
			var p = s.Points;
			a = i < p.Length ? p[i] : default;
			b = j < p.Length ? p[j] : default;
			c = k < p.Length ? p[k] : default;
		}
	}
}

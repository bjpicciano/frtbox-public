using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Resources;

internal sealed class PhysBodyDescArray : NativeObject, ICPhysBodyDescArray
{
	readonly PhysBodyDesc[] bodies;
	readonly PhysicsJoint[] joints;
	readonly List<int> surfaces = [];

	public PhysBodyDescArray( int count, int jointCount )
	{
		bodies = [.. Enumerable.Range( 0, Math.Max( 0, count ) ).Select( _ => new PhysBodyDesc() )];
		joints = [.. Enumerable.Range( 0, Math.Max( 0, jointCount ) ).Select( _ => new PhysicsJoint() )];
	}

	void ICPhysBodyDescArray.DeleteThis() { }
	ICPhysBodyDesc ICPhysBodyDescArray.Get( int index ) => index >= 0 && index < bodies.Length ? bodies[index] : null;
	IVPhysXJoint_t ICPhysBodyDescArray.GetJoint( int index ) => index >= 0 && index < joints.Length ? joints[index] : null;
	void ICPhysBodyDescArray.AddSurface( int surfaceIndex ) => surfaces.Add( surfaceIndex );

	public PhysicsData Build( string name )
	{
		var names = surfaces.Count > 0
			? [.. surfaces.Select( i => Sandbox.Surface.All.TryGetValue( i, out var s ) && !string.IsNullOrEmpty( s?.PhysicsName ) ? s.PhysicsName : "default" )]
			: new List<string> { "default" };
		int Surface( string surface )
		{
			if ( string.IsNullOrEmpty( surface ) ) surface = "default";
			var i = names.FindIndex( x => string.Equals( x, surface, StringComparison.OrdinalIgnoreCase ) );
			if ( i < 0 ) { i = names.Count; names.Add( surface ); }
			return i;
		}

		bool hasBones = bodies.Any( b => b.Bone.Length > 0 );
		var parts = new List<PhysicsPart>();
		foreach ( var b in bodies )
		{
			var part = new PhysicsPart
			{
				Bone = b.Bone,
				BindPose = b.BindPose,
				Mass = b.Mass,
				InertiaScale = b.InertiaScale,
				LinearDamping = b.LinearDamping,
				AngularDamping = b.AngularDamping,
			};
			var surface = Surface( SurfaceName( b.SurfaceToken ) );
			foreach ( var s in b.Shapes ) part.Shapes.Add( s.With( surface ) );
			parts.Add( part );
		}

		return new PhysicsData( name, parts, names, [["solid"]], hasBones, joints );
	}

	static string SurfaceName( StringToken token ) => token.Value == 0 ? "" : StringToken.GetValue( token.Value ) ?? "";
}

internal sealed class PhysBodyDescArrayFactory : ICPhysBodyDescArrayStatic
{
	ICPhysBodyDescArray ICPhysBodyDescArrayStatic.Create( int count, int jointCount ) => new PhysBodyDescArray( count, jointCount );
}

internal sealed unsafe class PhysBodyDesc : Fields.CPhysBodyDesc, ICPhysBodyDesc
{
	public List<PhysicsShape> Shapes { get; } = [];
	public string Bone { get; private set; } = "";
	public Transform BindPose { get; private set; } = Transform.Zero;
	public StringToken SurfaceToken { get; private set; }
	public float Mass => m_flMass;
	public float InertiaScale => m_flInertiaScale > 0 ? m_flInertiaScale : 1;
	public float LinearDamping => m_flLinearDamping;
	public float AngularDamping => m_flAngularDamping;

	void ICPhysBodyDesc.SetBoneName( string boneName ) => Bone = boneName ?? "";
	void ICPhysBodyDesc.SetSurface( StringToken surface ) => SurfaceToken = surface;
	void ICPhysBodyDesc.SetBindPose( Transform transform ) => BindPose = transform;

	void ICPhysBodyDesc.AddSphere( Sphere sphere ) => Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Sphere, Point0 = sphere.Center, Radius = sphere.Radius } );

	void ICPhysBodyDesc.AddCapsule( Capsule capsule ) => Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Capsule, Point0 = capsule.CenterA, Point1 = capsule.CenterB, Radius = capsule.Radius } );

	// Extents are half sizes, as the native box hull took them
	void ICPhysBodyDesc.AddBox( Vector3 extents, Transform transform )
	{
		var corners = new Vector3[8];
		for ( int i = 0; i < 8; i++ )
			corners[i] = transform.PointToWorld( new Vector3( (i & 1) == 0 ? -extents.x : extents.x, (i & 2) == 0 ? -extents.y : extents.y, (i & 4) == 0 ? -extents.z : extents.z ) );
		Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Hull, Points = corners } );
	}

	void ICPhysBodyDesc.AddHull( IntPtr pPoints, int nNumPoints, Transform transform ) => AddHull( pPoints, nNumPoints, transform );

	// The convex hull of the points is the shape; simplifying it is the physics backend's to do or not
	void ICPhysBodyDesc.AddHull( IntPtr pPoints, int nNumPoints, Transform transform, float flPrecisionDegrees, float flPrecisionInches, int nMaxFaces, int nMaxEdges, int nMaxVerts, int nAlgo )
		=> AddHull( pPoints, nNumPoints, transform );

	void AddHull( IntPtr pPoints, int count, Transform transform )
	{
		if ( pPoints == IntPtr.Zero || count < 4 ) return;
		var source = new ReadOnlySpan<Vector3>( (void*)pPoints, count );
		var points = new Vector3[count];
		for ( int i = 0; i < count; i++ ) points[i] = transform.PointToWorld( source[i] );
		Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Hull, Points = points } );
	}

	void ICPhysBodyDesc.AddMesh( IntPtr pVertices, uint nNumVertices, IntPtr pIndices, uint nNumIndices, IntPtr pMaterials )
	{
		if ( pVertices == IntPtr.Zero || pIndices == IntPtr.Zero || nNumIndices < 3 ) return;
		var vertices = new ReadOnlySpan<Vector3>( (void*)pVertices, (int)nNumVertices ).ToArray();
		var indices = new ReadOnlySpan<uint>( (void*)pIndices, (int)(nNumIndices - nNumIndices % 3) );
		// A mesh with an index past its vertices is refused whole, as native refused it: the managed checks read the caller's
		// span, which can change before it gets here
		var triangles = new int[indices.Length];
		for ( int i = 0; i < triangles.Length; i++ )
		{
			if ( indices[i] >= nNumVertices ) return;
			triangles[i] = (int)indices[i];
		}
		var materials = pMaterials == IntPtr.Zero ? [] : new ReadOnlySpan<byte>( (void*)pMaterials, triangles.Length / 3 ).ToArray();
		Shapes.Add( new PhysicsShape { Kind = PhysicsShapeKind.Mesh, Points = vertices, Indices = triangles, TriangleSurfaces = materials } );
	}
}

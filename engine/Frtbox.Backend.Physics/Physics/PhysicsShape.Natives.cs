using Frtbox.Backend.Core;

namespace Frtbox.Backend.Physics;

partial class PhysicsShape
{
	void IIPhysicsShape.AddCollisionFunctionMask( byte nMask )
	{
		var before = FunctionMask;
		FunctionMask |= nMask;
		if ( before != FunctionMask ) Changed( false );
	}

	void IIPhysicsShape.RemoveCollisionFunctionMask( byte nMask )
	{
		var before = FunctionMask;
		FunctionMask = (byte)(FunctionMask & ~nMask);
		if ( before != FunctionMask ) Changed( false );
	}

	byte IIPhysicsShape.GetCollisionFunctionMask() => FunctionMask;

	bool IIPhysicsShape.HasTag( uint tag ) => Tags.Has( tag );

	bool IIPhysicsShape.AddTag( uint tag )
	{
		if ( !Tags.Add( tag ) ) return false;
		TagsChanged();
		return true;
	}

	bool IIPhysicsShape.RemoveTag( uint tag )
	{
		if ( !Tags.Remove( tag ) ) return false;
		TagsChanged();
		return true;
	}

	bool IIPhysicsShape.ClearTags()
	{
		if ( !Tags.Clear() ) return false;
		TagsChanged();
		return true;
	}

	void TagsChanged()
	{
		FilterVersion = -1;
		Changed( false );
	}

	IIPhysicsBody IIPhysicsShape.GetBody() => Body;

	void IIPhysicsShape.SetMaterialIndex( StringToken name )
	{
		var surface = SurfacePropertyController.Instance.Find( name.Value );
		var index = surface?.Index ?? 0;
		if ( index == SurfaceIndex ) return;
		SurfaceIndex = index;
		Changed( false );
		Body?.MassChanged();
	}

	void IIPhysicsShape.SetSurfaceIndex( int nSurfaceIndex, int index )
	{
		if ( index < 0 ) return;
		var surfaces = MaterialSurfaces ?? [];
		if ( index >= surfaces.Length )
		{
			var grown = new int[index + 1];
			Array.Fill( grown, -1 );
			surfaces.CopyTo( grown, 0 );
			surfaces = grown;
		}

		surfaces[index] = nSurfaceIndex;
		MaterialSurfaces = surfaces;
	}

	string IIPhysicsShape.GetMaterialName() => Surface?.Name ?? "";

	PhysicsShapeType IIPhysicsShape.GetType_Native() => ShapeType;

	unsafe void IIPhysicsShape.UpdateMeshShape( int numVertices, IntPtr vertices, int numIndices, IntPtr indices )
	{
		if ( Kind != ShapeKind.Mesh || numVertices <= 0 || numIndices < 3 || vertices == IntPtr.Zero || indices == IntPtr.Zero ) return;
		var newIndices = new ReadOnlySpan<int>( (void*)indices, numIndices - numIndices % 3 ).ToArray();

		// An index outside the new vertices leaves the shape as it was, as native did
		foreach ( var index in newIndices )
			if ( (uint)index >= (uint)numVertices ) return;

		Vertices = new ReadOnlySpan<Vector3>( (void*)vertices, numVertices ).ToArray();
		Indices = newIndices;
		TriangleMaterials = null;
		Mesh = null;
		Changed( true );
	}

	unsafe void IIPhysicsShape.UpdateHeightShape( IntPtr pHeights, IntPtr pMaterials, int x, int y, int w, int h, float SizeScale, float HeightScale )
	{
		if ( Kind != ShapeKind.HeightField || HeightField is null ) return;
		HeightField.Update( (ushort*)pHeights, (byte*)pMaterials, x, y, w, h, SizeScale, HeightScale );
		TriangleMaterials = null;
		Changed( true );
	}

	void IIPhysicsShape.UpdateSphereShape( Vector3 vCenter, float flRadius )
	{
		if ( Kind != ShapeKind.Sphere ) return;
		Center = vCenter;
		Radius = MathF.Max( flRadius, 0.001f );
		Changed( true );
		Body?.MassChanged();
	}

	void IIPhysicsShape.UpdateCapsuleShape( Vector3 vCenter1, Vector3 vCenter2, float flRadius )
	{
		if ( Kind == ShapeKind.Sphere )
		{
			// A sphere updated as a capsule becomes one, as native's capsule-capable sphere did
			Kind = ShapeKind.Capsule;
			ReleaseNativeShape();
		}

		if ( Kind != ShapeKind.Capsule ) return;
		PointA = vCenter1;
		PointB = vCenter2;
		Radius = MathF.Max( flRadius, 0.001f );
		Changed( true );
		Body?.MassChanged();
	}

	unsafe void IIPhysicsShape.UpdateHullShape( Vector3 position, Rotation rotation, int nVertexCount, IntPtr pvVertexBase )
	{
		if ( Kind != ShapeKind.Hull && Kind != ShapeKind.Box ) return;
		var hull = ConvexHull.Build( new ReadOnlySpan<Vector3>( (void*)pvVertexBase, nVertexCount ) );
		if ( !hull.IsValid ) return;
		if ( Kind == ShapeKind.Box ) ReleaseNativeShape();
		Kind = ShapeKind.Hull;
		Hull = hull;
		SharedHull = null;
		Local = new Transform( position, rotation );
		Changed( true );
		Body?.MassChanged();
	}

	void IIPhysicsShape.UpdateBoxShape( Vector3 vCenter, Rotation qRotation, Vector3 vExtents )
	{
		if ( Kind == ShapeKind.Hull ) ReleaseNativeShape();
		if ( Kind != ShapeKind.Box && Kind != ShapeKind.Hull ) return;
		Kind = ShapeKind.Box;
		Hull = null;
		SharedHull = null;
		Local = new Transform( vCenter, qRotation );
		Extents = vExtents.Abs();
		Changed( true );
		Body?.MassChanged();
	}

	void ReleaseNativeShape() => Body?.World?.ReleaseNativeShape( this );

	IIPhysicsShape IIPhysicsShape.ManagedObject() => this;

	void IIPhysicsShape.SetTrigger( bool trigger )
	{
		if ( Trigger == trigger ) return;
		Trigger = trigger;
		Changed( false );
		Body?.MassChanged();
	}

	bool IIPhysicsShape.IsTrigger() => Trigger;

	void IIPhysicsShape.GetTriangulation( out Vector3[] positions, out uint[] indices )
	{
		var vertices = new List<Vector3>();
		var triangles = new List<int>();
		Triangulate( vertices, triangles );
		positions = [.. vertices];
		indices = new uint[triangles.Count];
		for ( int i = 0; i < triangles.Count; i++ ) indices[i] = (uint)triangles[i];
	}

	void IIPhysicsShape.GetTriangulationForNavmesh( ICUtlVectorVector arrVectors, ICUtlVectorUInt32 arrIndices, BBox bounds )
	{
		if ( arrVectors is not UtlVectorVector vectors || arrIndices is not UtlVectorUInt32 indexList ) return;

		// Navmesh generation asks once per tile, so large meshes and fields are cut by the tile in their own frame rather than triangulated whole
		var tx = Body?.Transform ?? global::Transform.Zero;
		var local = LocalBounds( bounds, tx );
		var vertices = navmeshVertices ??= [];
		var indices = navmeshIndices ??= [];
		vertices.Clear();
		indices.Clear();

		if ( Kind == ShapeKind.Mesh )
		{
			if ( Vertices is null || Indices is null ) return;
			var outVertices = vectors.Items;
			var outIndices = indexList.Items;

			if ( Contains( local, MeshBounds( Vertices ) ) )
			{
				uint first = (uint)outVertices.Count;
				outVertices.AddRange( Vertices );
				foreach ( var index in Indices ) outIndices.Add( first + (uint)index );
				return;
			}

			void Add( int t )
			{
				Vector3 a = Vertices[Indices[t]], b = Vertices[Indices[t + 1]], c = Vertices[Indices[t + 2]];
				if ( !TriangleBounds( a, b, c ).Overlaps( local ) ) return;
				uint i = (uint)outVertices.Count;
				outVertices.Add( a ); outVertices.Add( b ); outVertices.Add( c );
				outIndices.Add( i ); outIndices.Add( i + 1 ); outIndices.Add( i + 2 );
			}

			if ( TriangleGrid.For( Vertices, Indices ) is { } grid )
			{
				var near = navmeshTriangles ??= [];
				grid.Query( local, near );
				foreach ( var t in near ) Add( t * 3 );
			}
			else
			{
				for ( int t = 0; t + 2 < Indices.Length; t += 3 ) Add( t );
			}
			return;
		}
		else if ( Kind == ShapeKind.HeightField )
		{
			HeightField?.Triangulate( Local, vertices, indices, LocalBounds( local, Local ) );
		}
		else
		{
			Triangulate( vertices, indices );
		}

		var start = vectors.Items.Count;
		vectors.Items.AddRange( vertices );
		for ( int i = 0; i + 2 < indices.Count; i += 3 )
		{
			if ( !TriangleBounds( vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]] ).Overlaps( local ) ) continue;
			indexList.Items.Add( (uint)(start + indices[i]) );
			indexList.Items.Add( (uint)(start + indices[i + 1]) );
			indexList.Items.Add( (uint)(start + indices[i + 2]) );
		}
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vector3[], System.Runtime.CompilerServices.StrongBox<BBox>> meshBounds = new();

	static BBox MeshBounds( Vector3[] vertices ) => meshBounds.GetValue( vertices, v =>
	{
		var bounds = v.Length > 0 ? new BBox( v[0], v[0] ) : default;
		foreach ( var p in v ) bounds = bounds.AddPoint( p );
		return new( bounds );
	} ).Value;

	static bool Contains( in BBox outer, in BBox inner ) =>
		inner.Mins.x >= outer.Mins.x && inner.Mins.y >= outer.Mins.y && inner.Mins.z >= outer.Mins.z &&
		inner.Maxs.x <= outer.Maxs.x && inner.Maxs.y <= outer.Maxs.y && inner.Maxs.z <= outer.Maxs.z;

	[ThreadStatic] static List<Vector3> navmeshVertices;
	[ThreadStatic] static List<int> navmeshIndices;
	[ThreadStatic] static List<int> navmeshTriangles;

	static BBox TriangleBounds( Vector3 a, Vector3 b, Vector3 c ) => new( Vector3.Min( Vector3.Min( a, b ), c ), Vector3.Max( Vector3.Max( a, b ), c ) );

	static BBox LocalBounds( BBox bounds, in Transform frame )
	{
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		for ( int i = 0; i < 8; i++ )
		{
			var corner = new Vector3( (i & 1) != 0 ? bounds.Maxs.x : bounds.Mins.x, (i & 2) != 0 ? bounds.Maxs.y : bounds.Mins.y, (i & 4) != 0 ? bounds.Maxs.z : bounds.Mins.z );
			var p = frame.PointToLocal( corner );
			min = Vector3.Min( min, p );
			max = Vector3.Max( max, p );
		}
		return new BBox( min, max );
	}

	void IIPhysicsShape.GetOutline( ICUtlVectorVector arrVectors )
	{
		if ( arrVectors is not UtlVectorVector vectors ) return;
		var lines = new List<Vector3>();
		Outline( lines );
		vectors.Items.AddRange( lines );
	}

	Sphere IIPhysicsShape.AsSphere() => new( Center, Radius );

	Capsule IIPhysicsShape.AsCapsule() => new( PointA, PointB, Radius );

	void IIPhysicsShape.SetFriction( float f )
	{
		Friction = f;
		Changed( false );
	}

	float IIPhysicsShape.GetFriction() => EffectiveFriction;

	void IIPhysicsShape.SetLocalVelocity( Vector3 v )
	{
		LocalVelocity = v;
		Body?.Change( BodyChange.Surfaces );
	}

	Vector3 IIPhysicsShape.GetLocalVelocity() => LocalVelocity;

	void IIPhysicsShape.SetElasticity( float f )
	{
		Elasticity = f;
		Changed( false );
	}

	void IIPhysicsShape.SetRollingResistance( float f ) => RollingResistance = f;

	void IIPhysicsShape.SetIgnoreTraces( bool b ) => IgnoreTraces = b;

	void IIPhysicsShape.SetHasNoMass( bool b )
	{
		if ( NoMass == b ) return;
		NoMass = b;
		Body?.MassChanged();
	}

	// The world bounds carry Box3D's speculative margin, as native's; the local ones (native's BuildBounds at identity) don't
	BBox IIPhysicsShape.BuildBounds() => Bounds( Body?.Transform ?? global::Transform.Zero ).Grow( PhysicsWorld.SpeculativeDistance );

	BBox IIPhysicsShape.LocalBounds() => Bounds( global::Transform.Zero );

	bool IIPhysicsShape.IsTouching( IIPhysicsShape pShape, bool bTriggers )
		=> pShape is PhysicsShape other && Body?.World is { } world && world.IsTouching( this, other, bTriggers );

	void IIPhysicsShape.ResetProxy() => Changed( false );
}

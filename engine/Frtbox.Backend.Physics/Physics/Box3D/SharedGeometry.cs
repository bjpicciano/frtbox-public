using System.Runtime.CompilerServices;
using Frtbox.Box3D;

namespace Frtbox.Backend.Physics;

internal sealed unsafe class SharedHull
{
	static readonly ConditionalWeakTable<object, SharedHull> bySource = [];

	public readonly ConvexHull Managed;
	b3HullData* native;
	bool nativeTried;

	SharedHull( ConvexHull managed ) => Managed = managed;

	// A model's hull past the half-edge limit is simplified, as s&box's model compile would have; run-time points past it become a bounding sphere, as native did
	public static SharedHull For( object source, ReadOnlySpan<Vector3> points )
	{
		if ( source is null ) return new SharedHull( Build( points, false ) );
		source = Identity( source );
		lock ( bySource )
		{
			if ( bySource.TryGetValue( source, out var shared ) ) return shared;
			shared = new SharedHull( Build( points, true ) );
			bySource.Add( source, shared );
			return shared;
		}
	}

	internal static object Identity( object source ) => source switch
	{
		IHullSource hull => hull.Identity,
		IMeshSource mesh => mesh.Identity,
		_ => source,
	};

	static ConvexHull Build( ReadOnlySpan<Vector3> points, bool simplify )
	{
		var started = System.Diagnostics.Stopwatch.GetTimestamp();
		var hull = ConvexHull.Build( points );
		if ( simplify && hull.IsValid && hull.HalfEdgeCount() > ConvexHull.MaxHalfEdges && Simplified( hull.Vertices ) is { } simpler )
		{
			hull = simpler;
			PhysicsStats.HullSimplified();
		}
		PhysicsStats.HullBuilt( System.Diagnostics.Stopwatch.GetTimestamp() - started );
		return hull;
	}

	// Box3D builds hulls greedily up to a vertex budget, so the budget is lowered until the hull fits (V vertices have at most 3V - 6 edges)
	static ConvexHull Simplified( Vector3[] points )
	{
		if ( !Box3DRuntime.Ensure() ) return null;
		foreach ( var budget in (ReadOnlySpan<int>)[128, 96, 64, 44, 32, 24, 16, 12, 8] )
		{
			b3HullData* data;
			fixed ( Vector3* p = points ) data = B3.b3CreateHull( (b3Vec3*)p, points.Length, budget );
			if ( data is null ) continue;
			if ( data->pointOffset == 0 )
			{
				B3.b3DestroyHull( data );
				continue;
			}

			var kept = new Vector3[data->vertexCount];
			var source = (Vector3*)((byte*)data + data->pointOffset);
			for ( int i = 0; i < kept.Length; i++ ) kept[i] = source[i];
			B3.b3DestroyHull( data );

			var hull = ConvexHull.Build( kept );
			if ( hull.IsValid && hull.HalfEdgeCount() <= ConvexHull.MaxHalfEdges ) return hull;
		}

		return null;
	}

	public static SharedHull Of( ConvexHull hull ) => new( hull );

	public b3HullData* Native
	{
		get
		{
			lock ( this )
			{
				if ( nativeTried ) return native;
				nativeTried = true;
				var points = Managed.Vertices;
				if ( points.Length >= 4 )
				{
					fixed ( Vector3* p = points )
						native = B3.b3CreateHull( (b3Vec3*)p, points.Length, MaxHullVertices );
				}
				return native;
			}
		}
	}

	// Box3D's limit is 255 vertices; s&box's 256 half-edges keep a hull well under it
	const int MaxHullVertices = 255;

	~SharedHull()
	{
		if ( native is not null ) B3.b3DestroyHull( native );
	}
}

// Box3D's mesh shapes point at the data rather than copy it, and take their scale per shape
internal sealed unsafe class SharedMesh
{
	readonly record struct Key( float X, float Y, float Z, float W );

	static readonly ConditionalWeakTable<object, Dictionary<Key, WeakReference<SharedMesh>>> bySource = [];

	readonly Vector3[] vertices;
	readonly int[] indices;
	readonly byte[] materials;
	b3MeshData* native;
	bool nativeTried;

	public readonly Vector3 Scale;

	SharedMesh( Vector3[] vertices, int[] indices, byte[] materials, Vector3 scale )
	{
		this.vertices = vertices;
		this.indices = indices;
		this.materials = materials;
		Scale = scale;
	}

	public int MaxMaterial
	{
		get
		{
			if ( materials is null ) return -1;
			var max = 0;
			foreach ( var m in materials ) if ( m > max ) max = m;
			return max;
		}
	}

	// Null for an offset, or a rotation with a non-uniform scale: Box3D's per-shape scale cannot express them
	public static SharedMesh For( object source, in Transform xform, ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> triangles, ReadOnlySpan<byte> triangleMaterials )
	{
		if ( source is null || vertices.Length < 3 || triangles.Length < 3 ) return null;
		source = SharedHull.Identity( source );
		var scale = xform.Scale;
		var rotation = xform.Rotation;
		var uniform = MathF.Abs( scale.x - scale.y ) < 1e-6f && MathF.Abs( scale.x - scale.z ) < 1e-6f;
		var turned = MathF.Abs( rotation.w ) < 1 - 1e-7f;
		if ( xform.Position.LengthSquared > 1e-12f || (turned && !uniform) || !(scale.x != 0 && scale.y != 0 && scale.z != 0) ) return null;

		var key = turned ? new Key( rotation.x, rotation.y, rotation.z, rotation.w ) : default;
		lock ( bySource )
		{
			var placements = bySource.GetOrCreateValue( source );
			if ( placements.TryGetValue( key, out var weak ) && weak.TryGetTarget( out var existing ) ) return existing.WithScale( scale );

			var placed = new Vector3[vertices.Length];
			for ( int i = 0; i < placed.Length; i++ ) placed[i] = turned ? rotation * vertices[i] : vertices[i];
			var mesh = new SharedMesh( placed, triangles[..(triangles.Length - triangles.Length % 3)].ToArray(), triangleMaterials.Length > 0 ? triangleMaterials.ToArray() : null, Vector3.One );
			placements[key] = new WeakReference<SharedMesh>( mesh );
			mesh.Prebuild();
			return mesh.WithScale( scale );
		}
	}

	public static SharedMesh Own( Vector3[] vertices, int[] indices, byte[] triangleMaterials )
	{
		var mesh = new SharedMesh( vertices, indices, triangleMaterials, Vector3.One );
		mesh.Prebuild();
		return mesh;
	}

	// Building the tree is most of a large scene's first flush, so it runs while the scene loads
	void Prebuild() => ThreadPool.UnsafeQueueUserWorkItem( static mesh => _ = mesh.Native, this, preferLocal: false );

	SharedMesh scaledFrom;

	SharedMesh WithScale( Vector3 scale )
	{
		if ( scale == Scale ) return this;
		return new SharedMesh( vertices, indices, materials, scale ) { scaledFrom = this };
	}

	public b3MeshData* Native
	{
		get
		{
			if ( scaledFrom is not null ) return scaledFrom.Native;
			lock ( this )
			{
				if ( nativeTried ) return native;
				nativeTried = true;
				var triangleCount = indices.Length / 3;
				if ( vertices.Length < 3 || triangleCount < 1 ) return null;
				fixed ( Vector3* v = vertices )
				fixed ( int* i = indices )
				fixed ( byte* m = materials )
				{
					var def = new b3MeshDef
					{
						vertices = (b3Vec3*)v,
						indices = i,
						materialIndices = m,
						vertexCount = vertices.Length,
						triangleCount = triangleCount,
						identifyEdges = true,
					};
					var started = System.Diagnostics.Stopwatch.GetTimestamp();
					native = B3.b3CreateMesh( &def, null, 0 );
					var built = System.Diagnostics.Stopwatch.GetTimestamp();
					if ( native is not null ) MapTriangles();
					PhysicsStats.MeshBuilt( triangleCount, built - started, System.Diagnostics.Stopwatch.GetTimestamp() - built );
				}

				return native;
			}
		}
	}

	int[] original;

	// Box3D sorts a mesh's triangles into its tree's order and drops degenerate ones; traces report the source's index
	public int OriginalTriangle( int box3dTriangle )
	{
		var map = (scaledFrom ?? this).original;
		return map is not null && (uint)box3dTriangle < (uint)map.Length ? map[box3dTriangle] : -1;
	}

	void MapTriangles()
	{
		var bySorted = new Dictionary<(int, int, int), int>( indices.Length / 3 );
		for ( int t = 0; t + 2 < indices.Length; t += 3 ) bySorted.TryAdd( Sorted( indices[t], indices[t + 1], indices[t + 2] ), t / 3 );

		var count = native->triangleCount;
		var triangles = (b3MeshTriangle*)((byte*)native + native->triangleOffset);
		original = new int[count];
		for ( int i = 0; i < count; i++ )
			original[i] = bySorted.TryGetValue( Sorted( triangles[i].index1, triangles[i].index2, triangles[i].index3 ), out var index ) ? index : -1;
	}

	static (int, int, int) Sorted( int a, int b, int c )
	{
		if ( a > b ) (a, b) = (b, a);
		if ( b > c ) (b, c) = (c, b);
		if ( a > b ) (a, b) = (b, a);
		return (a, b, c);
	}

	~SharedMesh()
	{
		if ( scaledFrom is null && native is not null ) B3.b3DestroyMesh( native );
	}
}

internal static class MeshPlacements
{
	readonly record struct Key( Vector3 Position, Rotation Rotation, Vector3 Scale );

	sealed class Placements
	{
		public int[] Indices;
		public readonly Dictionary<Key, WeakReference<Vector3[]>> Vertices = new();
	}

	static readonly ConditionalWeakTable<object, Placements> bySource = [];

	public static (Vector3[] Vertices, int[] Indices) For( object source, in Transform xform, ReadOnlySpan<Vector3> points, ReadOnlySpan<int> triangles )
	{
		var count = triangles.Length - triangles.Length % 3;
		if ( source is null ) return (Place( points, xform ), triangles[..count].ToArray());

		source = SharedHull.Identity( source );
		var key = new Key( xform.Position, xform.Rotation, xform.Scale );
		lock ( bySource )
		{
			var placements = bySource.GetOrCreateValue( source );
			placements.Indices ??= triangles[..count].ToArray();
			if ( placements.Vertices.TryGetValue( key, out var weak ) && weak.TryGetTarget( out var kept ) ) return (kept, placements.Indices);

			if ( placements.Vertices.Count >= 8 )
				foreach ( var (k, w) in placements.Vertices )
					if ( !w.TryGetTarget( out _ ) ) placements.Vertices.Remove( k );

			var vertices = Place( points, xform );
			placements.Vertices[key] = new WeakReference<Vector3[]>( vertices );
			return (vertices, placements.Indices);
		}
	}

	static Vector3[] Place( ReadOnlySpan<Vector3> points, in Transform xform )
	{
		var vertices = new Vector3[points.Length];
		for ( int i = 0; i < vertices.Length; i++ ) vertices[i] = xform.PointToWorld( points[i] );
		return vertices;
	}
}

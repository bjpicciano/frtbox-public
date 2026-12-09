using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Frtbox.Backend.ConVars;
using Frtbox.Box3D;

namespace Frtbox.Backend.Physics;

// The physics_debug_draw overlays: Box3D draws its world (shapes, joints, contacts, mass, bounds), and each thing it draws goes to the engine's callback as one member of DebugDrawArgs_t, as native's did.
internal static unsafe class DebugDraw
{
	// More than this and a shape (a large mesh, a height field) draws as its box
	const int MaxOutlinePoints = 60000;
	const int Segments = 16;

	[StructLayout( LayoutKind.Sequential )]
	struct Args
	{
		public StringArgs* String;
		public SegmentArgs* Segment;
		public PointArgs* Point;
		public BoundsArgs* Bounds;
		public TransformArgs* Transform;
		public ShapeArgs* Shape;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct StringArgs
	{
		public Vector3 Position;
		public byte* String;
		public Color Color;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct SegmentArgs
	{
		public Vector3 P1;
		public Vector3 P2;
		public Color Color;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct PointArgs
	{
		public Vector3 Position;
		public float Size;
		public Color Color;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct BoundsArgs
	{
		public BBox Box;
		public Color Color;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct TransformArgs
	{
		public Vector3 Position;
		public Rotation Rotation;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct ShapeArgs
	{
		public Vector3* Vertices;
		public int VertexCount;
		public int* Indices;
		public int IndexCount;
		public Vector3 Position;
		public Rotation Rotation;
		public Color Color;
		public byte Type;
	}

	// DrawShapeArgs_t's Type: an outline's indices are segments, a pair each
	const byte Lines = 0;

	sealed record Outline( Vector3[] Vertices, int[] Edges );

	// By Box3D's shape id: a shape whose geometry changes is made again there, under a new id
	static readonly ConcurrentDictionary<ulong, Outline> outlines = new();

	[ThreadStatic] static PhysicsWorld drawing;
	[ThreadStatic] static delegate* unmanaged[Stdcall]< Args*, void > sink;

	public static void Describe( ref b3WorldDef def )
	{
		def.createDebugShape = &CreateShape;
		def.destroyDebugShape = &DestroyShape;
	}

	public static void Draw( PhysicsWorld world, IntPtr callback )
	{
		if ( callback == IntPtr.Zero || !world.HasWorld ) return;
		bool shapes = NativeConVars.Int( "physics_debug_draw" ) != 0, joints = NativeConVars.Int( "physics_debug_draw_joints" ) != 0;
		bool contacts = NativeConVars.Int( "physics_debug_draw_contacts" ) != 0, mass = NativeConVars.Int( "physics_debug_draw_mass" ) != 0, bounds = NativeConVars.Int( "physics_debug_draw_bounds" ) != 0;
		if ( !(shapes || joints || contacts || mass || bounds) ) return;

		var draw = B3.b3DefaultDebugDraw();
		draw.DrawShapeFcn = &OnShape;
		draw.DrawSegmentFcn = &OnSegment;
		draw.DrawTransformFcn = &OnTransform;
		draw.DrawPointFcn = &OnPoint;
		draw.DrawSphereFcn = &OnSphere;
		draw.DrawCapsuleFcn = &OnCapsule;
		draw.DrawBoundsFcn = &OnBounds;
		draw.DrawBoxFcn = &OnBox;
		draw.DrawStringFcn = &OnString;
		draw.drawShapes = shapes;
		draw.drawJoints = joints;
		draw.drawJointExtras = joints;
		draw.drawContacts = contacts;
		draw.drawContactFeatures = contacts;
		draw.drawContactNormals = contacts;
		draw.drawContactForces = contacts;
		draw.drawMass = mass;
		draw.drawBounds = bounds;
		draw.drawIslands = bounds;
		draw.drawingBounds = new b3AABB { lowerBound = new b3Vec3 { x = -1e7f, y = -1e7f, z = -1e7f }, upperBound = new b3Vec3 { x = 1e7f, y = 1e7f, z = 1e7f } };

		world.Lock.EnterReadLock();
		try
		{
			if ( !world.HasWorld ) return;
			drawing = world;
			sink = (delegate* unmanaged[Stdcall]< Args*, void >)callback;
			B3.b3World_Draw( world.Id, &draw, ulong.MaxValue );
		}
		finally
		{
			drawing = null;
			sink = null;
			world.Lock.ExitReadLock();
		}
	}

	static Color ColorOf( b3HexColor hex ) => new( (((int)hex >> 16) & 0xff) / 255f, (((int)hex >> 8) & 0xff) / 255f, ((int)hex & 0xff) / 255f, 1 );

	static ulong Key( b3ShapeId id ) => *(ulong*)&id;

	// Box3D keeps what this returns with its shape and hands it to OnShape: the shape's own id, which is never zero
	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void* CreateShape( b3DebugShape* shape, void* context ) => (void*)Key( shape->shapeId );

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void DestroyShape( void* shape, void* context ) => outlines.TryRemove( (ulong)shape, out _ );

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnShape( void* userShape, b3Transform transform, b3HexColor color, void* context )
	{
		if ( drawing is null || userShape is null ) return;
		var key = (ulong)userShape;
		if ( !outlines.TryGetValue( key, out var outline ) )
		{
			var id = *(b3ShapeId*)&key;
			if ( drawing.ShapeOf( id ) is not { } shape ) return;
			outline = outlines.GetOrAdd( key, OutlineOf( shape ) );
		}

		Shape( outline.Vertices, outline.Edges, Box3DRuntime.T( transform ), ColorOf( color ) );
	}

	static Outline OutlineOf( PhysicsShape shape )
	{
		var lines = new List<Vector3>();
		if ( shape.Kind != ShapeKind.HeightField ) shape.Outline( lines );
		if ( lines.Count == 0 || lines.Count > MaxOutlinePoints )
		{
			var box = shape.Bounds( global::Transform.Zero );
			var corners = new Vector3[8];
			for ( int i = 0; i < 8; i++ ) corners[i] = new Vector3( (i & 1) != 0 ? box.Maxs.x : box.Mins.x, (i & 2) != 0 ? box.Maxs.y : box.Mins.y, (i & 4) != 0 ? box.Maxs.z : box.Mins.z );
			return new Outline( corners, BoxEdges );
		}

		var edges = new int[lines.Count];
		for ( int i = 0; i < edges.Length; i++ ) edges[i] = i;
		return new Outline( [.. lines], edges );
	}

	static readonly int[] BoxEdges = [0, 1, 1, 3, 3, 2, 2, 0, 4, 5, 5, 7, 7, 6, 6, 4, 0, 4, 1, 5, 2, 6, 3, 7];

	static void Shape( ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> edges, in Transform transform, Color color )
	{
		if ( sink is null || vertices.IsEmpty || edges.Length < 2 ) return;
		fixed ( Vector3* v = vertices )
		fixed ( int* e = edges )
		{
			var shape = new ShapeArgs { Vertices = v, VertexCount = vertices.Length, Indices = e, IndexCount = edges.Length, Position = transform.Position, Rotation = transform.Rotation, Color = color, Type = Lines };
			var args = new Args { Shape = &shape };
			sink( &args );
		}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnSegment( b3Vec3 a, b3Vec3 b, b3HexColor color, void* context )
	{
		if ( sink is null ) return;
		var segment = new SegmentArgs { P1 = Box3DRuntime.V( a ), P2 = Box3DRuntime.V( b ), Color = ColorOf( color ) };
		var args = new Args { Segment = &segment };
		sink( &args );
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnTransform( b3Transform transform, void* context )
	{
		if ( sink is null ) return;
		var at = new TransformArgs { Position = Box3DRuntime.V( transform.p ), Rotation = Box3DRuntime.Q( transform.q ) };
		var args = new Args { Transform = &at };
		sink( &args );
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnPoint( b3Vec3 position, float size, b3HexColor color, void* context )
	{
		if ( sink is null ) return;
		var point = new PointArgs { Position = Box3DRuntime.V( position ), Size = size, Color = ColorOf( color ) };
		var args = new Args { Point = &point };
		sink( &args );
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnSphere( b3Vec3 center, float radius, b3HexColor color, float alpha, void* context )
		=> Rounded( Box3DRuntime.V( center ), Box3DRuntime.V( center ), radius, ColorOf( color ) );

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnCapsule( b3Vec3 a, b3Vec3 b, float radius, b3HexColor color, float alpha, void* context )
		=> Rounded( Box3DRuntime.V( a ), Box3DRuntime.V( b ), radius, ColorOf( color ) );

	// A ring at each end, the arcs over each end in two planes and the sides between them; a sphere where the ends meet
	static void Rounded( Vector3 bottom, Vector3 top, float radius, Color color )
	{
		var axis = top - bottom;
		var length = axis.Length;
		var rotation = length > 1e-5f ? Rotation.FromToRotation( Vector3.Up, axis / length ) : Rotation.Identity;
		Span<Vector3> points = stackalloc Vector3[Segments * 8 + 8];
		Span<int> edges = stackalloc int[Segments * 8 + 8];
		int count = 0;

		Arc( points, edges, ref count, top, rotation, Vector3.Forward, Vector3.Left, radius, 0, Segments );
		if ( length > 1e-5f ) Arc( points, edges, ref count, bottom, rotation, Vector3.Forward, Vector3.Left, radius, 0, Segments );
		Span<Vector3> sides = [Vector3.Forward, Vector3.Left];
		foreach ( var side in sides )
		{
			Arc( points, edges, ref count, top, rotation, side, Vector3.Up, radius, 0, Segments / 2 );
			Arc( points, edges, ref count, bottom, rotation, side, Vector3.Up, radius, Segments / 2, Segments / 2 );
			if ( length <= 1e-5f ) continue;
			for ( int sign = -1; sign <= 1; sign += 2 )
			{
				edges[count] = count;
				points[count++] = top + rotation * (side * sign * radius);
				edges[count] = count;
				points[count++] = bottom + rotation * (side * sign * radius);
			}
		}

		Shape( points[..count], edges[..count], global::Transform.Zero, color );
	}

	static void Arc( Span<Vector3> points, Span<int> edges, ref int count, Vector3 center, Rotation rotation, Vector3 x, Vector3 y, float radius, int from, int steps )
	{
		for ( int i = 0; i < steps; i++ )
			for ( int k = 0; k < 2; k++ )
			{
				var angle = MathF.PI * 2 * (from + i + k) / Segments;
				edges[count] = count;
				points[count++] = center + rotation * ((x * MathF.Cos( angle ) + y * MathF.Sin( angle )) * radius);
			}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnBounds( b3AABB box, b3HexColor color, void* context )
	{
		if ( sink is null ) return;
		var bounds = new BoundsArgs { Box = new BBox( Box3DRuntime.V( box.lowerBound ), Box3DRuntime.V( box.upperBound ) ), Color = ColorOf( color ) };
		var args = new Args { Bounds = &bounds };
		sink( &args );
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnBox( b3Vec3 extents, b3Transform transform, b3HexColor color, void* context )
	{
		Span<Vector3> corners = stackalloc Vector3[8];
		for ( int i = 0; i < 8; i++ ) corners[i] = new Vector3( (i & 1) != 0 ? extents.x : -extents.x, (i & 2) != 0 ? extents.y : -extents.y, (i & 4) != 0 ? extents.z : -extents.z );
		Shape( corners, BoxEdges, Box3DRuntime.T( transform ), ColorOf( color ) );
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnString( b3Vec3 position, byte* text, b3HexColor color, void* context )
	{
		if ( sink is null || text is null ) return;
		var label = new StringArgs { Position = Box3DRuntime.V( position ), String = text, Color = ColorOf( color ) };
		var args = new Args { String = &label };
		sink( &args );
	}
}

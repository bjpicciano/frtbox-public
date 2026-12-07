namespace Frtbox.Backend.Physics;

internal enum ShapeKind
{
	Sphere,
	Capsule,
	Box,
	Hull,
	Mesh,
	HeightField,
}

internal sealed partial class PhysicsShape : NativeObject, IIPhysicsShape
{
	protected override string ManagedHandleType => "PhysicsShape";

	internal PhysicsBody Body;
	internal ShapeKind Kind;

	internal Vector3 Center;
	internal float Radius;
	internal Vector3 PointA, PointB;
	internal Transform Local = global::Transform.Zero;
	internal Vector3 Extents;
	internal ConvexHull Hull;
	internal SharedHull SharedHull;
	internal Vector3[] Vertices;
	internal int[] Indices;

	internal SharedMesh Mesh;
	internal HeightFieldData HeightField;

	internal int[] MaterialSurfaces;
	internal byte[] TriangleMaterials;

	internal readonly ShapeTags Tags = new();
	internal byte FunctionMask = (byte)(CollisionFunction.SolidContact | CollisionFunction.TouchEvent);
	internal bool Trigger;
	internal bool IgnoreTraces;
	internal bool NoMass;

	internal float Friction = -1;
	internal float Elasticity = -1;
	internal float RollingResistance = -1;
	internal int SurfaceIndex;
	internal Vector3 LocalVelocity;

	internal int FilterClass = -1;
	internal int FilterVersion = -1;

	public PhysicsShape( PhysicsBody body, ShapeKind kind )
	{
		Body = body;
		Kind = kind;
	}

	internal bool IsSolid => !Trigger && (FunctionMask & (byte)CollisionFunction.SolidContact) != 0;

	internal bool IsSensor => !IsSolid;

	internal bool HasTouchEvents => (FunctionMask & (byte)CollisionFunction.TouchEvent) != 0;
	internal bool HasTouchPersists => (FunctionMask & (byte)CollisionFunction.TouchPersists) != 0;

	internal PhysicsShapeType ShapeType => Kind switch
	{
		ShapeKind.Sphere => PhysicsShapeType.SHAPE_SPHERE,
		ShapeKind.Capsule => PhysicsShapeType.SHAPE_CAPSULE,
		ShapeKind.Box or ShapeKind.Hull => PhysicsShapeType.SHAPE_HULL,
		ShapeKind.Mesh => PhysicsShapeType.SHAPE_MESH,
		_ => PhysicsShapeType.SHAPE_HEIGHTFIELD,
	};

	internal SurfaceProperties Surface => SurfacePropertyController.Instance.Get( SurfaceIndex ) ?? SurfacePropertyController.Instance.Get( 0 );

	internal float EffectiveFriction => Friction >= 0 ? Friction : Surface?.Friction ?? 0.8f;
	internal float EffectiveElasticity => Elasticity >= 0 ? Elasticity : Surface?.Elasticity ?? 0f;

	internal int SurfaceOfTriangle( int triangle )
	{
		if ( TriangleMaterials is { } materials && MaterialSurfaces is { } surfaces && (uint)triangle < (uint)materials.Length )
		{
			var material = materials[triangle];
			if ( material < surfaces.Length && surfaces[material] >= 0 ) return surfaces[material];
		}

		return SurfaceIndex;
	}

	internal int SurfaceOfMaterial( int material )
	{
		if ( MaterialSurfaces is { } surfaces && (uint)material < (uint)surfaces.Length && surfaces[material] >= 0 ) return surfaces[material];
		return SurfaceIndex;
	}

	internal void Changed( bool geometry ) => Body?.ShapesChanged( geometry );

	internal MassProperties MassProperties()
	{
		if ( NoMass ) return default;
		var density = Surface?.Density ?? 1000f;
		if ( density <= 0 ) density = 1000f;

		return Kind switch
		{
			ShapeKind.Sphere => Physics.MassProperties.Sphere( Center, Radius, density ),
			ShapeKind.Capsule => Physics.MassProperties.Capsule( PointA, PointB, Radius, density ),
			ShapeKind.Box => Physics.MassProperties.Box( Local.Position, Local.Rotation, Extents, density ),
			ShapeKind.Hull when Hull is { IsValid: true } => Physics.MassProperties.Mesh( Hull.Vertices, Hull.Triangles, Local, density ),
			_ => default,
		};
	}

	internal float Volume()
	{
		var m = MassProperties();
		var density = Surface?.Density ?? 1000f;
		return density > 0 ? m.Mass / (density * Units.CubicMetresPerCubicInch) : 0;
	}

	internal BBox Bounds( in Transform tx )
	{
		switch ( Kind )
		{
			case ShapeKind.Sphere:
				{
					var c = tx.PointToWorld( Center );
					return new BBox( c - Radius, c + Radius );
				}
			case ShapeKind.Capsule:
				{
					var a = tx.PointToWorld( PointA );
					var b = tx.PointToWorld( PointB );
					return new BBox( Vector3.Min( a, b ) - Radius, Vector3.Max( a, b ) + Radius );
				}
		}

		// A static mesh is asked again and again from where it stays: each answer transforms every vertex
		if ( Kind is ShapeKind.Mesh or ShapeKind.Hull )
		{
			var geometry = Kind == ShapeKind.Mesh ? Vertices : Hull?.Vertices;

			// Unturned, a vertex lands at position + vertex * scale exactly, which keeps each axis's order: the extreme vertices give the bounds
			var placed = tx.ToWorld( Local );
			if ( placed.Rotation.Equals( Rotation.Identity ) && Extremes( geometry ) is var (min, max) )
			{
				var a = placed.Position + min * placed.Scale;
				var b = placed.Position + max * placed.Scale;
				return new BBox( Vector3.Min( a, b ), Vector3.Max( a, b ) );
			}

			if ( boundsCache is { } c && ReferenceEquals( c.Geometry, geometry ) && Same( c.At, tx ) && Same( c.Local, Local ) ) return c.Bounds;
			var made = PointBounds( tx );
			boundsCache = new BoundsCache( tx, Local, geometry, made );
			return made;
		}

		return PointBounds( tx );
	}

	sealed record BoundsCache( Transform At, Transform Local, object Geometry, BBox Bounds );
	BoundsCache boundsCache;

	static bool Same( in Transform a, in Transform b ) => a.Position.Equals( b.Position ) && a.Rotation.Equals( b.Rotation ) && a.Scale.Equals( b.Scale );

	sealed record Extreme( Vector3[] Of, Vector3 Min, Vector3 Max );
	Extreme extremes;

	(Vector3 Min, Vector3 Max)? Extremes( Vector3[] points )
	{
		if ( points is not { Length: > 0 } ) return null;
		if ( extremes is { } e && ReferenceEquals( e.Of, points ) ) return (e.Min, e.Max);

		Vector3 min = points[0], max = points[0];
		foreach ( var p in points )
		{
			min = Vector3.Min( min, p );
			max = Vector3.Max( max, p );
		}
		extremes = new Extreme( points, min, max );
		return (min, max);
	}

	BBox PointBounds( in Transform tx )
	{
		var bounds = new BBox( new Vector3( float.MaxValue ), new Vector3( float.MinValue ) );
		var any = false;
		var local = tx.ToWorld( Local );
		foreach ( var p in LocalPoints() )
		{
			var w = local.PointToWorld( p );
			bounds = any ? bounds.AddPoint( w ) : new BBox( w, w );
			any = true;
		}

		return any ? bounds : new BBox( tx.Position, tx.Position );
	}

	IEnumerable<Vector3> LocalPoints()
	{
		switch ( Kind )
		{
			case ShapeKind.Box:
				foreach ( var p in ConvexHull.Box( Extents ).Vertices ) yield return p;
				break;
			case ShapeKind.Hull:
				if ( Hull is not null ) foreach ( var p in Hull.Vertices ) yield return p;
				break;
			case ShapeKind.Mesh:
				if ( Vertices is not null ) foreach ( var p in Vertices ) yield return p;
				break;
			case ShapeKind.HeightField:
				if ( HeightField is not null )
				{
					var b = HeightField.LocalBounds;
					yield return b.Mins;
					yield return b.Maxs;
				}
				break;
		}
	}

	internal void Triangulate( List<Vector3> vertices, List<int> indices )
	{
		int baseIndex = vertices.Count;
		switch ( Kind )
		{
			case ShapeKind.Sphere:
				Tessellation.Sphere( Center, Radius, vertices, indices );
				return;
			case ShapeKind.Capsule:
				Tessellation.Capsule( PointA, PointB, Radius, vertices, indices );
				return;
			case ShapeKind.Box:
				AddHull( ConvexHull.Box( Extents ) );
				return;
			case ShapeKind.Hull:
				if ( Hull is { IsValid: true } ) AddHull( Hull );
				return;
			case ShapeKind.Mesh:
				if ( Vertices is null || Indices is null ) return;
				foreach ( var v in Vertices ) vertices.Add( v );
				foreach ( var i in Indices ) indices.Add( baseIndex + i );
				return;
			case ShapeKind.HeightField:
				HeightField?.Triangulate( Local, vertices, indices, null );
				return;
		}

		void AddHull( ConvexHull hull )
		{
			foreach ( var v in hull.Vertices ) vertices.Add( Local.PointToWorld( v ) );
			foreach ( var i in hull.Triangles ) indices.Add( baseIndex + i );
		}
	}

	internal void Outline( List<Vector3> lines )
	{
		switch ( Kind )
		{
			case ShapeKind.Box:
			case ShapeKind.Hull:
				var hull = Kind == ShapeKind.Box ? ConvexHull.Box( Extents ) : Hull;
				if ( hull is null ) return;
				foreach ( var (a, b) in hull.Edges() )
				{
					lines.Add( Local.PointToWorld( hull.Vertices[a] ) );
					lines.Add( Local.PointToWorld( hull.Vertices[b] ) );
				}
				return;
		}

		var vertices = new List<Vector3>();
		var indices = new List<int>();
		Triangulate( vertices, indices );
		for ( int i = 0; i + 2 < indices.Count; i += 3 )
		{
			for ( int k = 0; k < 3; k++ )
			{
				lines.Add( vertices[indices[i + k]] );
				lines.Add( vertices[indices[i + (k + 1) % 3]] );
			}
		}
	}

	protected override void OnFree()
	{
		Body?.World?.ReleaseNativeShape( this );
		base.OnFree();
	}
}

[Flags]
internal enum CollisionFunction : byte
{
	SolidContact = 1 << 0,
	TouchEvent = 1 << 1,
	SelfCollisions = 1 << 2,
	TouchPersists = 1 << 3,
}

internal sealed class ShapeTags
{
	public const int Max = 16;

	uint[] tags = [];

	public ReadOnlySpan<uint> All => Volatile.Read( ref tags );

	public bool Has( uint tag ) => Array.IndexOf( Volatile.Read( ref tags ), tag ) >= 0;

	public bool Add( uint tag )
	{
		if ( tag == 0 ) return false;
		var current = tags;
		if ( Array.IndexOf( current, tag ) >= 0 || current.Length >= Max ) return false;
		var next = new uint[current.Length + 1];
		current.CopyTo( next, 0 );
		next[^1] = tag;
		Volatile.Write( ref tags, next );
		return true;
	}

	public bool Remove( uint tag )
	{
		var current = tags;
		var index = Array.IndexOf( current, tag );
		if ( index < 0 ) return false;
		var next = new uint[current.Length - 1];
		Array.Copy( current, 0, next, 0, index );
		Array.Copy( current, index + 1, next, index, current.Length - index - 1 );
		Volatile.Write( ref tags, next );
		return true;
	}

	public bool Clear()
	{
		var had = tags.Length > 0;
		Volatile.Write( ref tags, [] );
		return had;
	}
}

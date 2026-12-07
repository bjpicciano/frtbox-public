using System.Numerics;
using Frtbox.Assets.Models;

namespace Frtbox.Import.Meshes;

public static class Primitives
{
	public static MeshSurface? Build( RenderPrimitiveSource p )
	{
		var b = new Builder();
		switch ( p.Kind )
		{
			case RenderPrimitiveKind.Box: Box( b, p.Dimensions, Math.Max( 1, p.SegmentsX ), Math.Max( 1, p.SegmentsY ), Math.Max( 1, p.SegmentsZ ), p.MaxU, p.MaxV ); break;
			case RenderPrimitiveKind.Plane: Grid( b, Vector3.Zero, Vector3.UnitX * p.Width, Vector3.UnitY * p.Height, Math.Max( 1, p.SegmentsX ), Math.Max( 1, p.SegmentsY ), p.MaxU, p.MaxV ); break;
			case RenderPrimitiveKind.Sphere: Sphere( b, p.Radius, Math.Max( 3, p.SegmentsX ), Math.Max( 2, p.SegmentsY ), p.MaxU, p.MaxV ); break;
			case RenderPrimitiveKind.Cylinder: Cylinder( b, p.Radius, p.Height, Math.Max( 3, p.SegmentsX ), p.MaxU, p.MaxV ); break;
			default: return null;
		}
		var surface = b.Surface( p.Material );
		if ( p.Invert )
		{
			surface.Indices = Coordinates.ReverseWinding( surface.Indices );
			for ( int i = 0; i < surface.Normals.Length; i++ ) surface.Normals[i] = -surface.Normals[i];
		}
		return MeshAssembler.TransformSurface( surface, Coordinates.FromOriginAngles( p.Origin, p.Angles ) );
	}

	sealed class Builder
	{
		public readonly List<Vector3> Positions = [], Normals = [];
		public readonly List<Vector2> Uvs = [];
		public readonly List<int> Indices = [];

		public int Add( Vector3 p, Vector3 n, Vector2 uv )
		{
			Positions.Add( p );
			Normals.Add( n );
			Uvs.Add( uv );
			return Positions.Count - 1;
		}

		public MeshSurface Surface( string material ) => new()
		{
			Material = material,
			Positions = [.. Positions],
			Normals = [.. Normals],
			UVs = [[.. Uvs]],
			Indices = [.. Indices],
		};
	}

	static void Grid( Builder b, Vector3 centre, Vector3 u, Vector3 v, int su, int sv, float maxU, float maxV )
	{
		var normal = Vector3.Normalize( Vector3.Cross( u, v ) );
		int first = b.Positions.Count;
		for ( int j = 0; j <= sv; j++ )
			for ( int i = 0; i <= su; i++ )
			{
				float fu = (float)i / su, fv = (float)j / sv;
				b.Add( centre + u * ( fu - 0.5f ) + v * ( fv - 0.5f ), normal, new Vector2( fu * maxU, ( 1 - fv ) * maxV ) );
			}
		for ( int j = 0; j < sv; j++ )
			for ( int i = 0; i < su; i++ )
			{
				int a = first + j * ( su + 1 ) + i, c = a + su + 1;
				b.Indices.AddRange( [a, a + 1, c + 1, a, c + 1, c] );
			}
	}

	static void Box( Builder b, Vector3 size, int sx, int sy, int sz, float maxU, float maxV )
	{
		var h = size / 2;
		// Each face: centre, u axis, v axis (u × v is the outward normal), segment counts.
		Grid( b, new Vector3( h.X, 0, 0 ), new Vector3( 0, size.Y, 0 ), new Vector3( 0, 0, size.Z ), sy, sz, maxU, maxV );
		Grid( b, new Vector3( -h.X, 0, 0 ), new Vector3( 0, -size.Y, 0 ), new Vector3( 0, 0, size.Z ), sy, sz, maxU, maxV );
		Grid( b, new Vector3( 0, h.Y, 0 ), new Vector3( -size.X, 0, 0 ), new Vector3( 0, 0, size.Z ), sx, sz, maxU, maxV );
		Grid( b, new Vector3( 0, -h.Y, 0 ), new Vector3( size.X, 0, 0 ), new Vector3( 0, 0, size.Z ), sx, sz, maxU, maxV );
		Grid( b, new Vector3( 0, 0, h.Z ), new Vector3( size.X, 0, 0 ), new Vector3( 0, size.Y, 0 ), sx, sy, maxU, maxV );
		Grid( b, new Vector3( 0, 0, -h.Z ), new Vector3( -size.X, 0, 0 ), new Vector3( 0, size.Y, 0 ), sx, sy, maxU, maxV );
	}

	static void Sphere( Builder b, float radius, int segments, int rings, float maxU, float maxV )
	{
		for ( int r = 0; r <= rings; r++ )
		{
			float theta = MathF.PI * r / rings; // 0 at +Z
			for ( int s = 0; s <= segments; s++ )
			{
				float phi = 2 * MathF.PI * s / segments;
				var n = new Vector3( MathF.Sin( theta ) * MathF.Cos( phi ), MathF.Sin( theta ) * MathF.Sin( phi ), MathF.Cos( theta ) );
				b.Add( n * radius, n, new Vector2( (float)s / segments * maxU, (float)r / rings * maxV ) );
			}
		}
		for ( int r = 0; r < rings; r++ )
			for ( int s = 0; s < segments; s++ )
			{
				int a = r * ( segments + 1 ) + s, c = a + segments + 1;
				// Counter-clockwise seen from outside: down the ring (c), then around (a + 1).
				if ( r > 0 ) b.Indices.AddRange( [a, c, a + 1] );
				if ( r < rings - 1 ) b.Indices.AddRange( [a + 1, c, c + 1] );
			}
	}

	static void Cylinder( Builder b, float radius, float height, int segments, float maxU, float maxV )
	{
		float hz = height / 2;
		for ( int s = 0; s <= segments; s++ )
		{
			float phi = 2 * MathF.PI * s / segments;
			var n = new Vector3( MathF.Cos( phi ), MathF.Sin( phi ), 0 );
			b.Add( n * radius + new Vector3( 0, 0, hz ), n, new Vector2( (float)s / segments * maxU, 0 ) );
			b.Add( n * radius - new Vector3( 0, 0, hz ), n, new Vector2( (float)s / segments * maxU, maxV ) );
		}
		for ( int s = 0; s < segments; s++ )
		{
			int top = s * 2, bottom = top + 1, nextTop = top + 2, nextBottom = top + 3;
			b.Indices.AddRange( [top, bottom, nextBottom, top, nextBottom, nextTop] );
		}
		foreach ( var (z, sign) in new[] { (hz, 1f), (-hz, -1f) } )
		{
			int centre = b.Add( new Vector3( 0, 0, z ), new Vector3( 0, 0, sign ), new Vector2( 0.5f * maxU, 0.5f * maxV ) );
			int first = b.Positions.Count;
			for ( int s = 0; s <= segments; s++ )
			{
				float phi = 2 * MathF.PI * s / segments;
				b.Add( new Vector3( MathF.Cos( phi ) * radius, MathF.Sin( phi ) * radius, z ), new Vector3( 0, 0, sign ), new Vector2( ( 0.5f + 0.5f * MathF.Cos( phi ) ) * maxU, ( 0.5f - 0.5f * MathF.Sin( phi ) * sign ) * maxV ) );
			}
			for ( int s = 0; s < segments; s++ )
				b.Indices.AddRange( sign > 0 ? [centre, first + s, first + s + 1] : [centre, first + s + 1, first + s] );
		}
	}
}

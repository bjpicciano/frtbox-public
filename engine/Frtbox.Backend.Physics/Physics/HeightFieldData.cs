using Frtbox.Box3D;

namespace Frtbox.Backend.Physics;

// Native's layout: samples over local X (slow) and Z (fast), heights along +Y; material 255 is a hole
internal sealed class HeightFieldData
{
	public const byte Hole = 255;

	public int SizeX;

	public int SizeY;

	public float SizeScale;
	public float HeightScale;
	public ushort[] Heights;
	public byte[] Materials;

	public unsafe HeightFieldData( ushort* heights, byte* materials, int sizeX, int sizeY, float sizeScale, float heightScale )
	{
		SizeX = sizeX;
		SizeY = sizeY;
		SizeScale = sizeScale;
		HeightScale = heightScale;
		Heights = new ReadOnlySpan<ushort>( heights, sizeX * sizeY ).ToArray();
		Materials = materials is null ? null : new ReadOnlySpan<byte>( materials, sizeX * sizeY ).ToArray();
	}

	public unsafe void Update( ushort* heights, byte* materials, int x, int y, int w, int h, float sizeScale, float heightScale )
	{
		SizeScale = sizeScale;
		HeightScale = heightScale;
		for ( int row = Math.Max( 0, y ); row < Math.Min( SizeY, y + h ); row++ )
			for ( int col = Math.Max( 0, x ); col < Math.Min( SizeX, x + w ); col++ )
			{
				var index = row * SizeX + col;
				if ( heights is not null ) Heights[index] = heights[index];
				if ( materials is not null )
				{
					Materials ??= new byte[SizeX * SizeY];
					Materials[index] = materials[(col - x) + (row - y) * w];
				}
			}
	}

	public float HeightAt( int slow, int fast ) => Heights[slow * SizeX + fast] * HeightScale;

	public Vector3 Point( int slow, int fast ) => new( slow * SizeScale, HeightAt( slow, fast ), fast * SizeScale );

	public byte CellMaterial( int slow, int fast ) => Materials is null ? (byte)0 : Materials[slow * SizeX + fast];

	public bool IsHole( int slow, int fast ) => CellMaterial( slow, fast ) == Hole;

	public BBox LocalBounds
	{
		get
		{
			ushort min = ushort.MaxValue, max = 0;
			foreach ( var v in Heights )
			{
				if ( v < min ) min = v;
				if ( v > max ) max = v;
			}
			if ( Heights.Length == 0 ) min = max = 0;
			return new BBox( new Vector3( 0, min * HeightScale, 0 ), new Vector3( (SizeY - 1) * SizeScale, max * HeightScale, (SizeX - 1) * SizeScale ) );
		}
	}

	public void CellTriangles( int slow, int fast, out Vector3 a, out Vector3 b, out Vector3 c, out Vector3 d )
	{
		a = Point( slow, fast );
		b = Point( slow, fast + 1 );
		c = Point( slow + 1, fast + 1 );
		d = Point( slow + 1, fast );
	}

	public void Triangulate( in Transform local, List<Vector3> vertices, List<int> indices, BBox? filter )
	{
		if ( filter is null )
		{
			int first = vertices.Count;
			for ( int s = 0; s < SizeY; s++ )
				for ( int f = 0; f < SizeX; f++ )
					vertices.Add( local.PointToWorld( Point( s, f ) ) );

			for ( int s = 0; s + 1 < SizeY; s++ )
				for ( int f = 0; f + 1 < SizeX; f++ )
				{
					if ( IsHole( s, f ) ) continue;
					int a = first + s * SizeX + f, b = a + 1, d = a + SizeX, c = d + 1;
					indices.Add( a ); indices.Add( b ); indices.Add( c );
					indices.Add( a ); indices.Add( c ); indices.Add( d );
				}

			return;
		}

		for ( int s = 0; s + 1 < SizeY; s++ )
			for ( int f = 0; f + 1 < SizeX; f++ )
			{
				if ( IsHole( s, f ) ) continue;
				CellTriangles( s, f, out var a, out var b, out var c, out var d );
				if ( filter is { } bounds )
				{
					var cell = new BBox( Vector3.Min( a, c ), Vector3.Max( a, c ) ).AddPoint( b ).AddPoint( d );
					if ( !cell.Overlaps( bounds ) ) continue;
				}

				int i = vertices.Count;
				vertices.Add( local.PointToWorld( a ) );
				vertices.Add( local.PointToWorld( b ) );
				vertices.Add( local.PointToWorld( c ) );
				vertices.Add( local.PointToWorld( d ) );
				indices.Add( i ); indices.Add( i + 1 ); indices.Add( i + 2 );
				indices.Add( i ); indices.Add( i + 2 ); indices.Add( i + 3 );
			}
	}

	public bool CellAt( Vector3 localPoint, out int slow, out int fast )
	{
		slow = (int)MathF.Floor( localPoint.x / SizeScale );
		fast = (int)MathF.Floor( localPoint.z / SizeScale );
		if ( slow == SizeY - 1 ) slow--;
		if ( fast == SizeX - 1 ) fast--;
		return slow >= 0 && fast >= 0 && slow < SizeY - 1 && fast < SizeX - 1;
	}

	public int MaxMaterial()
	{
		if ( Materials is null ) return -1;
		var max = 0;
		foreach ( var m in Materials )
			if ( m != Hole && m > max ) max = m;
		return max;
	}

	// Box3D's columns run along local X and its rows along local Z, so its grid is ours transposed in memory; 255 is Box3D's hole too
	public unsafe b3HeightFieldData* CreateNative()
	{
		int columns = SizeY, rows = SizeX;
		if ( columns < 2 || rows < 2 ) return null;
		var heights = new float[columns * rows];
		for ( int row = 0; row < rows; row++ )
			for ( int column = 0; column < columns; column++ )
				heights[row * columns + column] = Heights[column * SizeX + row];

		var cells = new byte[(columns - 1) * (rows - 1)];
		if ( Materials is not null )
		{
			for ( int row = 0; row + 1 < rows; row++ )
				for ( int column = 0; column + 1 < columns; column++ )
					cells[row * (columns - 1) + column] = CellMaterial( column, row );
		}

		fixed ( float* h = heights )
		fixed ( byte* m = cells )
		{
			var def = new b3HeightFieldDef
			{
				heights = h,
				materialIndices = m,
				scale = new b3Vec3 { x = SizeScale, y = HeightScale, z = SizeScale },
				countX = columns,
				countZ = rows,
				globalMinimumHeight = 0,
				globalMaximumHeight = ushort.MaxValue,
			};
			var data = B3.b3CreateHeightField( &def );
			if ( data is not null ) Interlocked.Increment( ref liveNative );
			return data;
		}
	}

	static int liveNative;

	internal static int LiveNative => Volatile.Read( ref liveNative );

	internal static unsafe void DestroyNative( b3HeightFieldData* data )
	{
		if ( data is null ) return;
		B3.b3DestroyHeightField( data );
		Interlocked.Decrement( ref liveNative );
	}

	public bool Raycast( Vector3 start, Vector3 delta, out float fraction, out Vector3 normal, out int slowCell, out int fastCell )
	{
		fraction = 1;
		normal = default;
		slowCell = fastCell = -1;
		var hit = false;

		var end = start + delta;
		var s0 = (int)MathF.Floor( MathF.Min( start.x, end.x ) / SizeScale ) - 1;
		var s1 = (int)MathF.Floor( MathF.Max( start.x, end.x ) / SizeScale ) + 1;
		var f0 = (int)MathF.Floor( MathF.Min( start.z, end.z ) / SizeScale ) - 1;
		var f1 = (int)MathF.Floor( MathF.Max( start.z, end.z ) / SizeScale ) + 1;
		s0 = Math.Max( s0, 0 ); f0 = Math.Max( f0, 0 );
		s1 = Math.Min( s1, SizeY - 2 ); f1 = Math.Min( f1, SizeX - 2 );

		for ( int s = s0; s <= s1; s++ )
			for ( int f = f0; f <= f1; f++ )
			{
				if ( IsHole( s, f ) ) continue;
				CellTriangles( s, f, out var a, out var b, out var c, out var d );
				if ( RayTriangle( start, delta, a, b, c, out var t, out var n ) && t < fraction ) { fraction = t; normal = n; slowCell = s; fastCell = f; hit = true; }
				if ( RayTriangle( start, delta, a, c, d, out t, out n ) && t < fraction ) { fraction = t; normal = n; slowCell = s; fastCell = f; hit = true; }
			}

		return hit;
	}

	public static bool RayTriangle( Vector3 origin, Vector3 delta, Vector3 a, Vector3 b, Vector3 c, out float t, out Vector3 normal )
	{
		t = 0;
		normal = default;
		var e1 = b - a;
		var e2 = c - a;
		var p = Vector3.Cross( delta, e2 );
		var det = Vector3.Dot( e1, p );
		if ( MathF.Abs( det ) < 1e-12f ) return false;
		var inv = 1 / det;
		var s = origin - a;
		var u = Vector3.Dot( s, p ) * inv;
		if ( u < 0 || u > 1 ) return false;
		var q = Vector3.Cross( s, e1 );
		var v = Vector3.Dot( delta, q ) * inv;
		if ( v < 0 || u + v > 1 ) return false;
		t = Vector3.Dot( e2, q ) * inv;
		if ( t < 0 || t > 1 ) return false;
		normal = Vector3.Cross( e1, e2 ).Normal;
		if ( Vector3.Dot( normal, delta ) > 0 ) normal = -normal;
		return true;
	}
}

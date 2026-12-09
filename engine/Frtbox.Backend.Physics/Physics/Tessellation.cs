namespace Frtbox.Backend.Physics;

internal static class Tessellation
{
	const int Rings = 8;
	const int Segments = 12;

	public static void Sphere( Vector3 center, float radius, List<Vector3> vertices, List<int> indices )
		=> Capsule( center, center, radius, vertices, indices );

	public static void Capsule( Vector3 a, Vector3 b, float radius, List<Vector3> vertices, List<int> indices )
	{
		var axis = b - a;
		var length = axis.Length;
		var rotation = length > 1e-5f ? Rotation.FromToRotation( Vector3.Up, axis / length ) : Rotation.Identity;
		int start = vertices.Count;

		for ( int ring = 0; ring <= Rings; ring++ )
		{
			var phi = MathF.PI * ring / Rings;
			var y = MathF.Cos( phi );
			var r = MathF.Sin( phi );
			var center = ring <= Rings / 2 ? b : a;
			for ( int seg = 0; seg < Segments; seg++ )
			{
				var theta = MathF.PI * 2 * seg / Segments;
				var local = new Vector3( r * MathF.Cos( theta ), r * MathF.Sin( theta ), y ) * radius;
				vertices.Add( center + rotation * local );
			}

			if ( ring == Rings / 2 && length > 1e-5f )
			{
				for ( int seg = 0; seg < Segments; seg++ )
				{
					var theta = MathF.PI * 2 * seg / Segments;
					vertices.Add( a + rotation * (new Vector3( MathF.Cos( theta ), MathF.Sin( theta ), 0 ) * radius) );
				}
			}
		}

		int rows = (vertices.Count - start) / Segments;
		for ( int row = 0; row + 1 < rows; row++ )
			for ( int seg = 0; seg < Segments; seg++ )
			{
				int next = (seg + 1) % Segments;
				int i0 = start + row * Segments + seg, i1 = start + row * Segments + next;
				int i2 = start + (row + 1) * Segments + seg, i3 = start + (row + 1) * Segments + next;
				indices.Add( i0 ); indices.Add( i2 ); indices.Add( i1 );
				indices.Add( i1 ); indices.Add( i2 ); indices.Add( i3 );
			}
	}
}

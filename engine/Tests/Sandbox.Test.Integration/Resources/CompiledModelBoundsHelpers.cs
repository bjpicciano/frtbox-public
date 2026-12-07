namespace ResourceTests;

// Upstream's other tests borrow these from CompiledModelBoundsTests, a removed path, so they stay under the same names
public static class CompiledModelBoundsTests
{
	internal const string MaterialPath = "materials/default/white.vmat";

	internal static Mesh Triangle()
	{
		var mesh = new Mesh( Material.Load( MaterialPath ) );
		mesh.CreateVertexBuffer( 3, new Vertex[]
		{
			new() { Position = new Vector3( 0, 0, 0 ), Normal = Vector3.Up },
			new() { Position = new Vector3( 32, 0, 0 ), Normal = Vector3.Up },
			new() { Position = new Vector3( 0, 32, 0 ), Normal = Vector3.Up }
		} );
		mesh.CreateIndexBuffer( 3, new[] { 0, 1, 2 } );
		mesh.Bounds = new BBox( Vector3.Zero, new Vector3( 32, 32, 0 ) );
		return mesh;
	}
}

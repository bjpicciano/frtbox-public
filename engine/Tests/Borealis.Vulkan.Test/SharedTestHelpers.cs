using Borealis;
using Borealis.Backend;
using Borealis.Content;
using Borealis.Gpu;
using Borealis.Vulkan;
using Borealis.Source2;
using Sandbox;

namespace BorealisVulkanTests;

// ObjectAttributeTests and ShaderFileTests read compiled content and aren't built here; the helpers other tests share stay under their names

internal static class ObjectAttributeTests
{
	internal static RenderMesh BoxMesh( BackendDevice backend, GpuMaterial material )
	{
		var vertices = new List<MeshVertex>();
		var indices = new List<uint>();
		Vector3[] normals = [Vector3.Forward, Vector3.Backward, Vector3.Left, Vector3.Right, Vector3.Up, Vector3.Down];
		foreach ( var n in normals )
		{
			var u = MathF.Abs( n.z ) > 0.5f ? Vector3.Forward : Vector3.Cross( Vector3.Up, n );
			var v = Vector3.Cross( n, u );
			var first = (uint)vertices.Count;
			vertices.Add( new MeshVertex( (n - u - v) * 50, n, new Vector2( 0, 1 ) ) );
			vertices.Add( new MeshVertex( (n + u - v) * 50, n, new Vector2( 1, 1 ) ) );
			vertices.Add( new MeshVertex( (n + u + v) * 50, n, new Vector2( 1, 0 ) ) );
			vertices.Add( new MeshVertex( (n - u + v) * 50, n, new Vector2( 0, 0 ) ) );
			indices.AddRange( [first, first + 1, first + 2, first, first + 2, first + 3] );
		}

		return BackendMesh.Create( backend, vertices.ToArray(), indices.ToArray(), material, "Box" );
	}
}

internal static class ShaderFileTests
{
	internal static ContentFiles Files => Fixtures.WithCompiledShaders();
}

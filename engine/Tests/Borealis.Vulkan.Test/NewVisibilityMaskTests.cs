using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Borealis.Vulkan;
using Sandbox;

namespace BorealisVulkanTests;

[TestClass]
[DoNotParallelize]
public class NewVisibilityMaskTests : RenderGpuTest
{
	/// <summary>
	/// A view's mask made over memory a freed buffer left set (all ones here) compacts only the triangles that own a sample: a
	/// wall added once the mask is made, its vertex bits past the range the view's first clear takes from the frame before
	/// (the screen's alone), three quarters hidden by the screen.
	/// </summary>
	[TestMethod]
	public void ANewMaskOverStaleMemoryCompactsOnlyOwnedTriangles()
	{
		using var backend = new BackendDevice( Device ) { GpuDrivenGeometry = true, GpuDrivenMeshes = true };
		if ( backend.Shaders.GpuDriven( backend.Shaders.Load( "shaders/depth_only.shader" ) ) is null ) Assert.Inconclusive( "depth_only has no GPU-driven form" );
		if ( !backend.SupportsDrawIndirectCount ) Assert.Inconclusive( "The device's counted draws cost their maximum count: no compaction" );

		var previousHost = RenderHost.Current;
		RenderHost.Current = new BackendRenderHost( backend );
		try
		{
			using var system = new RenderSystem { ParallelRecording = false };
			using var target = ViewTarget.Create( new Vector2Int( 320, 200 ), 1, TextureFormat.RGBA16161616F, TextureFormat.D32FS8, "New mask test" );
			var world = new RenderWorld();
			world.Lighting.SunShadowCascades = 0;

			// A screen in front of the wall's left three quarters, facing the camera either way
			var screenVertices = new MeshVertex[]
			{
				new( new Vector3( 200, -260, -100 ), Vector3.Backward, new Vector2( 0, 1 ) ),
				new( new Vector3( 200, 120, -100 ), Vector3.Backward, new Vector2( 1, 1 ) ),
				new( new Vector3( 200, 120, 360 ), Vector3.Backward, new Vector2( 1, 0 ) ),
				new( new Vector3( 200, -260, 360 ), Vector3.Backward, new Vector2( 0, 0 ) ),
			};
			var screen = BackendMesh.Create( backend, screenVertices, [0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2], backend.CreateMaterial( "Screen", new Color( 0.6f, 0.6f, 0.5f ) ), "Screen" );
			world.Add( new MeshObject( screen, Transform.Zero ) );

			// 250 by 250 quads, four triangles each sharing the quad's first vertex
			const int Quads = 250;
			var vertices = new List<MeshVertex>();
			var indices = new List<uint>();
			for ( int r = 0; r < Quads; r++ )
			{
				for ( int c = 0; c < Quads; c++ )
				{
					float y0 = -200 + 400f * c / Quads, y1 = -200 + 400f * (c + 1) / Quads, z0 = 260f * r / Quads, z1 = 260f * (r + 1) / Quads;
					var first = (uint)vertices.Count;
					vertices.Add( new MeshVertex( new Vector3( 300, y0, z0 ), Vector3.Backward, new Vector2( 0, 1 ) ) );
					vertices.Add( new MeshVertex( new Vector3( 300, y1, z0 ), Vector3.Backward, new Vector2( 1, 1 ) ) );
					vertices.Add( new MeshVertex( new Vector3( 300, y1, z1 ), Vector3.Backward, new Vector2( 1, 0 ) ) );
					vertices.Add( new MeshVertex( new Vector3( 300, y0, z1 ), Vector3.Backward, new Vector2( 0, 0 ) ) );
					indices.AddRange( [first, first + 1, first + 2, first, first + 2, first + 3, first, first + 2, first + 1, first, first + 3, first + 2] );
				}
			}

			var wall = BackendMesh.Create( backend, vertices.ToArray(), indices.ToArray(), backend.CreateMaterial( "Wall", new Color( 0.5f, 0.6f, 0.6f ) ), "Wall" );
			var triangles = indices.Count / 3;

			var view = new RenderView { Name = "New mask test", FieldOfView = 70, ZNear = 4, ZFar = 4000, ClearColor = new Color( 0.3f, 0.4f, 0.5f ), Viewport = new Rect( 0, 0, 320, 200 ) };
			view.Position = new Vector3( -300, 0, 130 );
			view.Rotation = Rotation.LookAt( Vector3.Forward );

			backend.GpuDriven = true;
			backend.GpuDrivenVisibility = true;
			void Frame( DrawCensus census = null )
			{
				backend.BeginFrame();
				RenderHost.Current.NextFrame();
				backend.Census = census;
				try
				{
					system.Render( world, view, target );
				}
				finally
				{
					backend.Census = null;
				}

				Device.WaitIdle();
			}

			Frame();
			Assert.IsTrue( backend.ExistingVisibility( system.MainPass ) is { } made && made.Mask.IsValid && made.ClearedFrame == 0, "the first frame made the view's mask, not yet cleared" );
			var stale = Device.BeginCommandList( QueueType.Graphics, "Stale mask" );
			stale.FillBuffer( backend.ExistingVisibility( system.MainPass ).Mask, uint.MaxValue );
			Device.Submit( stale );
			Device.WaitIdle();

			world.Add( new MeshObject( wall, Transform.Zero ) );
			Frame();
			var census = new DrawCensus();
			Frame( census );
			census.Resolve( Device );
			var compacted = census.Draws.Where( d => d.Kind?.Contains( "compacted", StringComparison.Ordinal ) == true ).Sum( d => d.Triangles );
			var kinds = string.Join( "; ", census.Draws.Select( d => $"{d.Pass} {d.Kind} {d.Triangles}" ) );

			Assert.AreEqual( 0, Device.ValidationErrors, "no validation errors" );
			Assert.IsTrue( compacted > 0 && compacted < triangles / 2, $"forward drew compacted triangles, fewer than half of the wall's {triangles:N0}: {kinds}" );
		}
		finally
		{
			Device.WaitIdle();
			RenderHost.Current = previousHost;
		}
	}
}

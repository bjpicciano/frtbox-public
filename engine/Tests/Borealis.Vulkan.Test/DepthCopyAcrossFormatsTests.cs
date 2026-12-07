using Borealis.Backend;
using Borealis.Gpu;
using Borealis.Vulkan;
using Borealis.Source2.Shaders;
using System.IO;
using System.Numerics;

namespace BorealisVulkanTests;

[TestClass]
public class DepthCopyAcrossFormatsTests : GpuTest
{
	const int Size = 64;

	BackendDevice backend;
	ShaderLibrary library;
	ShaderDefaults defaults;
	ShaderDrawer drawer;

	[TestInitialize]
	public void CreateDrawer()
	{
		backend = new BackendDevice( Device, ShaderFileTests.Files );
		library = backend.Shaders;
		defaults = new ShaderDefaults( Device );
		drawer = new ShaderDrawer( Device, library, defaults );
	}

	[TestCleanup]
	public void DestroyDrawer()
	{
		Device?.WaitIdle();
		drawer?.Dispose();
		backend?.Dispose();
		defaults?.Dispose();
	}

	[TestMethod]
	public void DepthOfAnotherFormatIsDrawnAcross()
	{
		var resolve = library.Load( "shaders/passes/frame/depthresolve.shader" );
		if ( resolve is null ) Missing.Content( "depthresolve isn't compiled" );

		var list = Device.BeginCommandList( QueueType.Graphics, "Depth drawn across" );
		var context = new GraphicsContext( Device, drawer, list );
		var textures = new List<TextureHandle>();
		TextureHandle Make( Format format, int samples, string name )
		{
			var texture = Device.CreateTexture( TextureInfo.RenderTarget( Size, Size, format, samples: samples, name: name ) );
			context.Track( texture, ImageLayout.Undefined );
			textures.Add( texture );
			return texture;
		}

		var depths = new Dictionary<int, TextureHandle>();
		foreach ( var samples in (int[])[1, 4] )
		{
			var depth = Device.CreateTexture( TextureInfo.RenderTarget( Size, Size, Format.D32Float, samples: samples, name: $"Depth x{samples}" ) );
			textures.Add( depth );
			list.Barrier( TextureBarrier.Transition( depth, ImageLayout.Undefined, ImageLayout.CopyDestination, PipelineStage.None, MemoryAccess.None, PipelineStage.Transfer, MemoryAccess.TransferWrite ) );
			list.ClearTexture( depth, default, 0.25f );
			context.Track( depth, ImageLayout.CopyDestination );
			depths[samples] = depth;
		}

		var readbacks = new List<BufferHandle>();
		foreach ( var (samples, depth) in depths )
		{
			var main = Make( Format.RGBA8Unorm, samples, $"Main x{samples}" );
			var grabbed = Make( Format.D32FloatS8Uint, 1, $"Grabbed x{samples} into one" );
			context.SetTarget( main, depth );
			Assert.IsFalse( context.CopyDepth( grabbed ), "a copy doesn't take another format" );

			context.Viewport = new Vector4( 8, 8, 16, 16 );
			Assert.IsFalse( context.CopyDepth( grabbed, resolve ), "a viewport off the depth's corner" );
			context.Viewport = new Vector4( 0, 0, Size, Size );
			Assert.IsTrue( context.CopyDepth( grabbed, resolve ) );
			Assert.AreEqual( main, context.Target, "the colour target is bound again" );
			Assert.AreEqual( depth, context.Depth, "the depth is bound again" );
			Assert.AreEqual<System.Numerics.Vector4>( new Vector4( 0, 0, Size, Size ), context.Viewport );

			if ( samples > 1 ) Assert.IsTrue( context.CopyDepth( Make( Format.D32FloatS8Uint, samples, "Grabbed x4 into four" ), resolve ) );

			var readback = Device.CreateBuffer( new BufferInfo { Size = Size * Size * 4, Memory = MemoryLocation.Readback, Name = $"Depth x{samples}" } );
			readbacks.Add( readback );
			context.CopyToBuffer( grabbed, readback );
		}

		context.Finish();
		Device.Wait( Device.Submit( list ) );

		foreach ( var readback in readbacks )
		{
			var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>( Device.Map( readback )[..(Size * Size * 4)] ).ToArray();
			Assert.IsTrue( values.All( d => d == 0.25f ), $"the grabbed depth is the bound one's (first {values[0]}, last {values[^1]})" );
		}

		context.Release();
		foreach ( var readback in readbacks ) Device.Destroy( readback );
		foreach ( var texture in textures ) Device.Destroy( texture );
	}
}

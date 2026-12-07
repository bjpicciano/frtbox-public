using Borealis.Gpu;
using Borealis.Vulkan;
using Borealis.Sdl;
using System.Numerics;

namespace BorealisVulkanTests;

[TestClass]
[DoNotParallelize]
public class PresentWaitTests
{
	// A hidden window's Fifo presents may not block, so the latch is set by hand where they didn't
	[TestMethod]
	public void AVSyncRoundTripLeavesNoWaitBeforePresenting()
	{
		if ( !SdlLibrary.IsAvailable ) Missing.Display( "No SDL3 library" );
		if ( !Device.IsSupported ) Missing.Gpu( "No Vulkan loader is installed" );
		if ( !Sdl.TryInit( out var error ) ) Missing.Display( error );

		var errors = new List<string>();
		try
		{
			using var window = new SdlWindow( new SdlWindowOptions { Title = "Borealis.Sdl vsync round trip test", Width = 320, Height = 240, Hidden = true } );
			using ( var device = CreateDevice( Sdl.VulkanInstanceExtensions, errors ) )
			{
				using ( var swapChain = device.CreateSwapChain( new SwapChainInfo { Surface = SurfaceSource.Custom( window.CreateVulkanSurface ), Width = 320, Height = 240, PresentMode = PresentMode.Immediate } ) )
				{
					swapChain.PresentOnThread = true;
					for ( int i = 0; i < 10; i++ ) Present( device, swapChain, new Vector4( i % 2, 0, 1, 1 ) );

					swapChain.SetPresentMode( PresentMode.Fifo );
					for ( int i = 0; i < 2 * SwapChain.PresentWaitsAfter; i++ ) Present( device, swapChain, new Vector4( 0, i % 2, 1, 1 ) );
					var latched = swapChain.PresentWaitsForGpu;
					if ( !latched ) typeof( SwapChain ).GetProperty( nameof( SwapChain.PresentWaitsForGpu ), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance )!.SetValue( swapChain, true );

					swapChain.SetPresentMode( PresentMode.Immediate );
					Assert.IsFalse( swapChain.PresentWaitsForGpu, $"the wait latched under Fifo (by its presents: {latched}) outlived the mode" );
					for ( int i = 0; i < 10; i++ ) Present( device, swapChain, new Vector4( 1, i % 2, 0, 1 ) );
				}

				device.WaitIdle();
			}
		}
		finally
		{
			Sdl.Quit();
		}

		Assert.AreEqual( 0, errors.Count, "Validation errors:\n" + string.Join( "\n", errors.Take( 10 ) ) );
	}

	static Device CreateDevice( IReadOnlyList<string> extensions, List<string> errors )
	{
		try
		{
			return Device.Create( new DeviceOptions
			{
				ApplicationName = "Borealis.Sdl test",
				Validation = true,
				InstanceExtensions = extensions,
				Message = m =>
				{
					if ( m.Severity == MessageSeverity.Error ) lock ( errors ) errors.Add( $"{m.Id}: {m.Text}" );
				},
			} );
		}
		catch ( GpuException e )
		{
			Missing.Gpu( e.Message );
			return null;
		}
	}

	static void Present( Device device, SwapChain swapChain, Vector4 color )
	{
		device.BeginFrame();
		Assert.IsTrue( swapChain.Acquire( out var image ), "No image to draw into" );

		var list = device.BeginCommandList( QueueType.Graphics, "Clear window" );
		list.Barrier( TextureBarrier.Transition( image, ImageLayout.Undefined, ImageLayout.CopyDestination, PipelineStage.Transfer, MemoryAccess.None, PipelineStage.Transfer, MemoryAccess.TransferWrite ) );
		list.ClearTexture( image, color );
		list.Barrier( TextureBarrier.Transition( image, ImageLayout.CopyDestination, ImageLayout.Present, PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.BottomOfPipe, MemoryAccess.None ) );
		device.Submit( list, swapChain: swapChain );
		swapChain.Present();
	}
}

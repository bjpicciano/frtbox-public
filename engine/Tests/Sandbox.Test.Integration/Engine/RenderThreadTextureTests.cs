using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EngineTests;

[TestClass]
[DoNotParallelize]
public class RenderThreadTextureTests
{
	// Longer than the test takes without waiting: a use that waits for the drawing waits until this lets it go
	const int ReleaseMs = 3000;

	static byte[] Pixels( int width, int height, Color32 color )
	{
		var pixels = new Color32[width * height];
		pixels.AsSpan().Fill( color );
		return MemoryMarshal.AsBytes( pixels.AsSpan() ).ToArray();
	}

	[TestMethod]
	public void TexturesDrawnBeforeAnUpdatePutOffAreMadeFromTheirPixels()
	{
		TestGraphics.Require();
		ThreadSafe.MarkMainThread();
		using var borealis = BorealisVulkanRenderBackend.Create( validation: true );

		const int size = 16;
		using var texture = Texture.Create( size, size, ImageFormat.RGBA8888 ).WithData( Pixels( size, size, new Color32( 0, 0, 255, 255 ) ) ).Finish();

		borealis.DrawingForTests( true );
		using var release = new Timer( _ => borealis.DrawingForTests( false ), null, ReleaseMs, Timeout.Infinite );
		texture.Update( Pixels( 4, 4, new Color32( 255, 0, 0, 255 ) ), 0, 0, 4, 4 );
		Assert.AreEqual( 1, borealis.TextureUpdatesStaged, "the update is put off until the frame is drawn" );

		string made = null;
		var renderThread = new Thread( () =>
		{
			ThreadSafe.MarkRenderThread();
			made = borealis.Device.InfoOf( borealis.TextureOf( texture ) ).Name;
		} );
		renderThread.Start();
		renderThread.Join();
		borealis.DrawingForTests( false );

		Assert.AreNotEqual( "Engine image without pixels", made, "the frame's draw made the copy from the texture's pixels" );
		var pixels = borealis.ReadPixels( texture );
		Assert.AreEqual( new Color32( 255, 0, 0, 255 ), pixels[1 * size + 1], "the update landed once the frame was drawn" );
		Assert.AreEqual( new Color32( 0, 0, 255, 255 ), pixels[10 * size + 10], "outside it, the pixels the texture was made with" );
		Assert.AreEqual( 0, borealis.ValidationErrors );
	}
}

using System;

namespace Frtbox.Backend.Render;

// Set by the resources module (frtbox_assetlib); without one, a compressed texture reads back as nothing
public static class BlockDecoding
{
	public delegate byte[] Decoder( ReadOnlySpan<byte> blocks, int width, int height );

	public static Decoder Bc7 { get; set; }

	// Linear float RGBA, rows top first
	public delegate float[] ImageDecoder( ReadOnlySpan<byte> file, out int width, out int height );

	public static ImageDecoder Exr { get; set; }
}

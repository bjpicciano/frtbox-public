using Frtbox.Import.Native;

namespace Frtbox.Import.Textures;

public static class BlockCompression
{
	static readonly Lazy<bool> available = new( () =>
	{
		if ( AssetLib.TryLocate() is null ) return false;
		// Loaded first: its imports bind to it only then, so the answer doesn't depend on what ran before
		try
		{
			AssetLib.EnsureLoaded();
			return EncodeBc7( new byte[64], 4, 4, perceptual: true ).Length == 16;
		}
		catch ( Exception e ) when ( e is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException ) { return false; }
	} );

	public static bool Available => available.Value;

	public static unsafe byte[] EncodeBc7( ReadOnlySpan<byte> rgba, int width, int height, bool perceptual )
	{
		if ( rgba.Length < width * height * 4 ) throw new ArgumentException( "fewer texels than the size", nameof( rgba ) );
		var blocks = new byte[TextureData.ImageBytes( width, height, TextureFormat.Bc7 )];
		fixed ( byte* src = rgba )
		fixed ( byte* dst = blocks )
			AssetLib.frt_bc7_encode( src, width, height, perceptual ? 1 : 0, dst );
		return blocks;
	}

	public static unsafe byte[] DecodeBc7( ReadOnlySpan<byte> blocks, int width, int height )
	{
		if ( blocks.Length < TextureData.ImageBytes( width, height, TextureFormat.Bc7 ) ) throw new ArgumentException( "fewer blocks than the size", nameof( blocks ) );
		var rgba = new byte[width * height * 4];
		fixed ( byte* src = blocks )
		fixed ( byte* dst = rgba )
			if ( AssetLib.frt_bc7_decode( src, width, height, dst ) == 0 ) throw new InvalidDataException( "an invalid BC7 block" );
		return rgba;
	}

	public static byte[] EncodeMips( IReadOnlyList<byte[]> mips, int width, int height, bool perceptual )
	{
		var levels = new byte[mips.Count][];
		int w = width, h = height;
		for ( int i = 0; i < mips.Count; i++ )
		{
			levels[i] = EncodeBc7( mips[i], w, h, perceptual );
			w = Math.Max( w >> 1, 1 );
			h = Math.Max( h >> 1, 1 );
		}
		var bytes = new byte[levels.Sum( l => l.Length )];
		int at = 0;
		foreach ( var l in levels )
		{
			l.CopyTo( bytes, at );
			at += l.Length;
		}
		return bytes;
	}
}

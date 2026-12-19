using System;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Resources;

internal sealed class ImageFormats : IImageLoaderStatic
{
	public static int Size( ImageFormat format, out bool blockCompressed )
	{
		blockCompressed = false;
		switch ( format )
		{
			case ImageFormat.DXT1:
			case ImageFormat.DXT1_ONEBITALPHA:
			case ImageFormat.ATI1N:
			case ImageFormat.R8G8B8_ETC2:
			case ImageFormat.R11_EAC:
				blockCompressed = true;
				return 8;

			case ImageFormat.DXT3:
			case ImageFormat.DXT5:
			case ImageFormat.DXT5_NM:
			case ImageFormat.ATI2N:
			case ImageFormat.BC6H:
			case ImageFormat.BC7:
			case ImageFormat.R8G8B8A8_ETC2_EAC:
			case ImageFormat.RG11_EAC:
				blockCompressed = true;
				return 16;

			case ImageFormat.I8:
			case ImageFormat.A8:
			case ImageFormat.LINEAR_I8:
				return 1;

			case ImageFormat.IA88:
			case ImageFormat.RGB565:
			case ImageFormat.BGR565:
			case ImageFormat.BGRX5551:
			case ImageFormat.BGRA4444:
			case ImageFormat.BGRA5551:
			case ImageFormat.LINEAR_BGRX5551:
			case ImageFormat.RGBX555:
			case ImageFormat.R16F:
			case ImageFormat.R16:
			case ImageFormat.I16F:
			case ImageFormat.D16:
			case ImageFormat.D15S1:
				return 2;

			case ImageFormat.RGB888:
			case ImageFormat.BGR888:
			case ImageFormat.LINEAR_RGB888:
			case ImageFormat.LINEAR_BGR888:
				return 3;

			case ImageFormat.RGBA16161616F:
			case ImageFormat.RGBA16161616:
			case ImageFormat.LINEAR_RGBA16161616:
			case ImageFormat.RG3232F:
			case ImageFormat.RG3232:
			case ImageFormat.D32FS8:
				return 8;

			case ImageFormat.RGB323232F:
				return 12;

			case ImageFormat.RGBA32323232F:
			case ImageFormat.RGBA32323232:
				return 16;

			default:
				return 4;
		}
	}

	public static int Bytes( int width, int height, int depth, ImageFormat format )
	{
		int size = Size( format, out bool blocks );
		width = Math.Max( width, 1 );
		height = Math.Max( height, 1 );
		depth = Math.Max( depth, 1 );

		return blocks ? ((width + 3) / 4) * ((height + 3) / 4) * depth * size : width * height * depth * size;
	}

	public static int Bytes( int width, int height, int depth, int mips, ImageFormat format )
	{
		int total = 0;
		for ( int i = 0; i < Math.Max( mips, 1 ); i++ )
		{
			total += Bytes( width, height, depth, format );
			if ( width <= 1 && height <= 1 && depth <= 1 ) break;
			width = Math.Max( width / 2, 1 );
			height = Math.Max( height / 2, 1 );
			depth = Math.Max( depth / 2, 1 );
		}

		return total;
	}

	public static int MipCount( int width, int height, int depth )
	{
		int largest = Math.Max( Math.Max( width, height ), Math.Max( depth, 1 ) );
		int count = 1;
		while ( largest > 1 ) { largest /= 2; count++; }
		return count;
	}

	int IImageLoaderStatic.GetMemRequired( int width, int height, int depth, ImageFormat format, bool mipmap )
	{
		return mipmap ? Bytes( width, height, depth, MipCount( width, height, depth ), format ) : Bytes( width, height, depth, format );
	}

	int IImageLoaderStatic.GetMemRequired( int width, int height, int depth, int mipmaps, ImageFormat format )
	{
		// No count asks for the whole chain, as TextureDataSize reads it
		return Bytes( width, height, depth, mipmaps > 0 ? mipmaps : MipCount( width, height, depth ), format );
	}
}

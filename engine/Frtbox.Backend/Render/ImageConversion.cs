using System;
using System.Runtime.CompilerServices;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Render;

// Colour space is not touched, as native's wasn't; block formats are decoded as native's were, since editor tools read material textures back
internal sealed unsafe class ImageConversion : IImageLoaderStatic
{
	bool IImageLoaderStatic.ConvertImageFormat( IntPtr src, ImageFormat srcFormat, IntPtr dst, ImageFormat dstFormat, int width, int height, int srcStride, int dstStride )
		=> Convert( (byte*)src, srcFormat, srcStride, (byte*)dst, dstFormat, dstStride, width, height );

	public static int PixelSize( ImageFormat format ) => Normalize( format ) switch
	{
		ImageFormat.RGBA8888 or ImageFormat.BGRA8888 or ImageFormat.ABGR8888 or ImageFormat.ARGB8888 or ImageFormat.BGRX8888 or ImageFormat.RGBX8888
			or ImageFormat.RGBA1010102 or ImageFormat.BGRA1010102 or ImageFormat.R32F or ImageFormat.RG1616F or ImageFormat.RG1616 or ImageFormat.R32_UINT => 4,
		ImageFormat.RGB888 or ImageFormat.BGR888 => 3,
		ImageFormat.I8 or ImageFormat.A8 => 1,
		ImageFormat.IA88 or ImageFormat.R16F or ImageFormat.R16 => 2,
		ImageFormat.RGBA16161616F or ImageFormat.RGBA16161616 or ImageFormat.RG3232F => 8,
		ImageFormat.RGB323232F => 12,
		ImageFormat.RGBA32323232F => 16,
		_ => 0,
	};

	public static ImageFormat Normalize( ImageFormat format ) => format switch
	{
		ImageFormat.LINEAR_RGBA8888 or ImageFormat.RGBA8888_LINEAR => ImageFormat.RGBA8888,
		ImageFormat.LINEAR_BGRA8888 or ImageFormat.BGRA8888_LINEAR or ImageFormat.LE_BGRA8888 => ImageFormat.BGRA8888,
		ImageFormat.LINEAR_BGRX8888 or ImageFormat.BGRX8888_LINEAR or ImageFormat.LE_BGRX8888 => ImageFormat.BGRX8888,
		ImageFormat.LINEAR_ABGR8888 => ImageFormat.ABGR8888,
		ImageFormat.LINEAR_ARGB8888 => ImageFormat.ARGB8888,
		ImageFormat.LINEAR_RGB888 => ImageFormat.RGB888,
		ImageFormat.LINEAR_BGR888 => ImageFormat.BGR888,
		ImageFormat.LINEAR_I8 => ImageFormat.I8,
		ImageFormat.LINEAR_RGBA16161616 => ImageFormat.RGBA16161616,
		_ => format,
	};

	public static bool CanConvert( ImageFormat format ) => PixelSize( format ) != 0;

	public static bool Convert( byte* src, ImageFormat srcFormat, int srcStride, byte* dst, ImageFormat dstFormat, int dstStride, int width, int height )
	{
		if ( src is null || dst is null || width < 0 || height < 0 ) return false;
		if ( srcFormat == ImageFormat.BC7 ) return FromBc7( src, dst, dstFormat, dstStride, width, height );
		if ( srcFormat is ImageFormat.DXT1 or ImageFormat.DXT5 ) return FromBc1Or3( src, srcFormat == ImageFormat.DXT5, dst, dstFormat, dstStride, width, height );
		srcFormat = Normalize( srcFormat );
		dstFormat = Normalize( dstFormat );
		int srcPixel = PixelSize( srcFormat ), dstPixel = PixelSize( dstFormat );
		if ( srcPixel == 0 || dstPixel == 0 ) return false;
		if ( srcStride <= 0 ) srcStride = width * srcPixel;
		if ( dstStride <= 0 ) dstStride = width * dstPixel;

		for ( int y = 0; y < height; y++ )
		{
			var s = src + (long)y * srcStride;
			var d = dst + (long)y * dstStride;
			if ( srcFormat == dstFormat )
			{
				Buffer.MemoryCopy( s, d, dstStride, (long)width * dstPixel );
				continue;
			}

			for ( int x = 0; x < width; x++ )
			{
				Write( d + x * dstPixel, dstFormat, Read( s + x * srcPixel, srcFormat ) );
			}
		}

		return true;
	}

	static bool FromBc7( byte* src, byte* dst, ImageFormat dstFormat, int dstStride, int width, int height )
	{
		if ( BlockDecoding.Bc7 is not { } decode || width == 0 || height == 0 ) return false;
		var blocks = new ReadOnlySpan<byte>( src, ((width + 3) / 4) * ((height + 3) / 4) * 16 );
		var rgba = decode( blocks, width, height );
		if ( rgba is null || rgba.Length < width * height * 4 ) return false;
		fixed ( byte* decoded = rgba ) return Convert( decoded, ImageFormat.RGBA8888, width * 4, dst, dstFormat, dstStride, width, height );
	}

	static bool FromBc1Or3( byte* src, bool bc3, byte* dst, ImageFormat dstFormat, int dstStride, int width, int height )
	{
		if ( width == 0 || height == 0 ) return true;
		int blocksWide = (width + 3) / 4, blocksHigh = (height + 3) / 4;
		var rgba = new byte[width * height * 4];
		Span<uint> colors = stackalloc uint[4];
		Span<byte> alphas = stackalloc byte[8];
		var block = src;
		for ( int by = 0; by < blocksHigh; by++ )
		{
			for ( int bx = 0; bx < blocksWide; bx++, block += bc3 ? 16 : 8 )
			{
				ulong alphaBits = 0;
				if ( bc3 )
				{
					byte a0 = block[0], a1 = block[1];
					alphas[0] = a0;
					alphas[1] = a1;
					if ( a0 > a1 ) for ( int i = 1; i < 7; i++ ) alphas[i + 1] = (byte)(((7 - i) * a0 + i * a1 + 3) / 7);
					else
					{
						for ( int i = 1; i < 5; i++ ) alphas[i + 1] = (byte)(((5 - i) * a0 + i * a1 + 2) / 5);
						alphas[6] = 0;
						alphas[7] = 255;
					}

					for ( int i = 0; i < 6; i++ ) alphaBits |= (ulong)block[2 + i] << (8 * i);
				}

				var color = bc3 ? block + 8 : block;
				int e0 = color[0] | color[1] << 8, e1 = color[2] | color[3] << 8;
				var (r0, g0, b0) = Expand565( e0 );
				var (r1, g1, b1) = Expand565( e1 );
				colors[0] = Pack( r0, g0, b0, 255 );
				colors[1] = Pack( r1, g1, b1, 255 );
				if ( bc3 || e0 > e1 )
				{
					colors[2] = Pack( (2 * r0 + r1) / 3, (2 * g0 + g1) / 3, (2 * b0 + b1) / 3, 255 );
					colors[3] = Pack( (r0 + 2 * r1) / 3, (g0 + 2 * g1) / 3, (b0 + 2 * b1) / 3, 255 );
				}
				else
				{
					colors[2] = Pack( (r0 + r1) / 2, (g0 + g1) / 2, (b0 + b1) / 2, 255 );
					colors[3] = 0;
				}

				uint indices = (uint)(color[4] | color[5] << 8 | color[6] << 16 | color[7] << 24);
				for ( int py = 0; py < 4; py++ )
				{
					int y = by * 4 + py;
					if ( y >= height ) break;
					for ( int px = 0; px < 4; px++ )
					{
						int x = bx * 4 + px, texel = py * 4 + px;
						if ( x >= width ) continue;
						var value = colors[(int)(indices >> (2 * texel)) & 3];
						if ( bc3 ) value = (value & 0x00FFFFFFu) | (uint)alphas[(int)(alphaBits >> (3 * texel)) & 7] << 24;
						System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian( rgba.AsSpan( (y * width + x) * 4 ), value );
					}
				}
			}
		}

		fixed ( byte* decoded = rgba ) return Convert( decoded, ImageFormat.RGBA8888, width * 4, dst, dstFormat, dstStride, width, height );

		static (int R, int G, int B) Expand565( int c ) => ((c >> 11 & 31) << 3 | (c >> 11 & 31) >> 2, (c >> 5 & 63) << 2 | (c >> 5 & 63) >> 4, (c & 31) << 3 | (c & 31) >> 2);

		static uint Pack( int r, int g, int b, int a ) => (uint)(r | g << 8 | b << 16 | a << 24);
	}

	const float Unorm8 = 1f / 255f, Unorm16 = 1f / 65535f, Unorm10 = 1f / 1023f;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static Vector4 Read( byte* p, ImageFormat format )
	{
		switch ( format )
		{
			case ImageFormat.RGBA8888: return new( p[0] * Unorm8, p[1] * Unorm8, p[2] * Unorm8, p[3] * Unorm8 );
			case ImageFormat.BGRA8888: return new( p[2] * Unorm8, p[1] * Unorm8, p[0] * Unorm8, p[3] * Unorm8 );
			case ImageFormat.ABGR8888: return new( p[3] * Unorm8, p[2] * Unorm8, p[1] * Unorm8, p[0] * Unorm8 );
			case ImageFormat.ARGB8888: return new( p[1] * Unorm8, p[2] * Unorm8, p[3] * Unorm8, p[0] * Unorm8 );
			case ImageFormat.BGRX8888: return new( p[2] * Unorm8, p[1] * Unorm8, p[0] * Unorm8, 1 );
			case ImageFormat.RGBX8888: return new( p[0] * Unorm8, p[1] * Unorm8, p[2] * Unorm8, 1 );
			case ImageFormat.RGB888: return new( p[0] * Unorm8, p[1] * Unorm8, p[2] * Unorm8, 1 );
			case ImageFormat.BGR888: return new( p[2] * Unorm8, p[1] * Unorm8, p[0] * Unorm8, 1 );
			case ImageFormat.I8: return new( p[0] * Unorm8, p[0] * Unorm8, p[0] * Unorm8, 1 );
			case ImageFormat.A8: return new( 0, 0, 0, p[0] * Unorm8 );
			case ImageFormat.IA88: return new( p[0] * Unorm8, p[0] * Unorm8, p[0] * Unorm8, p[1] * Unorm8 );
			case ImageFormat.R16F: return new( (float)((Half*)p)[0], 0, 0, 1 );
			case ImageFormat.RG1616F: return new( (float)((Half*)p)[0], (float)((Half*)p)[1], 0, 1 );
			case ImageFormat.RGBA16161616F: { var h = (Half*)p; return new( (float)h[0], (float)h[1], (float)h[2], (float)h[3] ); }
			case ImageFormat.R16: return new( ((ushort*)p)[0] * Unorm16, 0, 0, 1 );
			case ImageFormat.RG1616: return new( ((ushort*)p)[0] * Unorm16, ((ushort*)p)[1] * Unorm16, 0, 1 );
			case ImageFormat.RGBA16161616: { var u = (ushort*)p; return new( u[0] * Unorm16, u[1] * Unorm16, u[2] * Unorm16, u[3] * Unorm16 ); }
			case ImageFormat.R32F: return new( ((float*)p)[0], 0, 0, 1 );
			case ImageFormat.R32_UINT: return new( ((uint*)p)[0], 0, 0, 1 );
			case ImageFormat.RG3232F: return new( ((float*)p)[0], ((float*)p)[1], 0, 1 );
			case ImageFormat.RGB323232F: { var f = (float*)p; return new( f[0], f[1], f[2], 1 ); }
			case ImageFormat.RGBA32323232F: { var f = (float*)p; return new( f[0], f[1], f[2], f[3] ); }
			case ImageFormat.RGBA1010102:
				{
					var v = *(uint*)p;
					return new( (v & 1023) * Unorm10, ((v >> 10) & 1023) * Unorm10, ((v >> 20) & 1023) * Unorm10, (v >> 30) / 3f );
				}
			case ImageFormat.BGRA1010102:
				{
					var v = *(uint*)p;
					return new( ((v >> 20) & 1023) * Unorm10, ((v >> 10) & 1023) * Unorm10, (v & 1023) * Unorm10, (v >> 30) / 3f );
				}
			default: return default;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static byte U8( float v ) => (byte)(Math.Clamp( v, 0f, 1f ) * 255f + 0.5f);

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static ushort U16( float v ) => (ushort)(Math.Clamp( v, 0f, 1f ) * 65535f + 0.5f);

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static uint U10( float v ) => (uint)(Math.Clamp( v, 0f, 1f ) * 1023f + 0.5f);

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static void Write( byte* p, ImageFormat format, Vector4 c )
	{
		switch ( format )
		{
			case ImageFormat.RGBA8888: p[0] = U8( c.x ); p[1] = U8( c.y ); p[2] = U8( c.z ); p[3] = U8( c.w ); break;
			case ImageFormat.BGRA8888: p[0] = U8( c.z ); p[1] = U8( c.y ); p[2] = U8( c.x ); p[3] = U8( c.w ); break;
			case ImageFormat.ABGR8888: p[0] = U8( c.w ); p[1] = U8( c.z ); p[2] = U8( c.y ); p[3] = U8( c.x ); break;
			case ImageFormat.ARGB8888: p[0] = U8( c.w ); p[1] = U8( c.x ); p[2] = U8( c.y ); p[3] = U8( c.z ); break;
			case ImageFormat.BGRX8888: p[0] = U8( c.z ); p[1] = U8( c.y ); p[2] = U8( c.x ); p[3] = 255; break;
			case ImageFormat.RGBX8888: p[0] = U8( c.x ); p[1] = U8( c.y ); p[2] = U8( c.z ); p[3] = 255; break;
			case ImageFormat.RGB888: p[0] = U8( c.x ); p[1] = U8( c.y ); p[2] = U8( c.z ); break;
			case ImageFormat.BGR888: p[0] = U8( c.z ); p[1] = U8( c.y ); p[2] = U8( c.x ); break;
			case ImageFormat.I8: p[0] = U8( c.x ); break;
			case ImageFormat.A8: p[0] = U8( c.w ); break;
			case ImageFormat.IA88: p[0] = U8( c.x ); p[1] = U8( c.w ); break;
			case ImageFormat.R16F: ((Half*)p)[0] = (Half)c.x; break;
			case ImageFormat.RG1616F: ((Half*)p)[0] = (Half)c.x; ((Half*)p)[1] = (Half)c.y; break;
			case ImageFormat.RGBA16161616F: { var h = (Half*)p; h[0] = (Half)c.x; h[1] = (Half)c.y; h[2] = (Half)c.z; h[3] = (Half)c.w; break; }
			case ImageFormat.R16: ((ushort*)p)[0] = U16( c.x ); break;
			case ImageFormat.RG1616: ((ushort*)p)[0] = U16( c.x ); ((ushort*)p)[1] = U16( c.y ); break;
			case ImageFormat.RGBA16161616: { var u = (ushort*)p; u[0] = U16( c.x ); u[1] = U16( c.y ); u[2] = U16( c.z ); u[3] = U16( c.w ); break; }
			case ImageFormat.R32F: ((float*)p)[0] = c.x; break;
			case ImageFormat.R32_UINT: ((uint*)p)[0] = (uint)Math.Max( 0f, c.x ); break;
			case ImageFormat.RG3232F: ((float*)p)[0] = c.x; ((float*)p)[1] = c.y; break;
			case ImageFormat.RGB323232F: { var f = (float*)p; f[0] = c.x; f[1] = c.y; f[2] = c.z; break; }
			case ImageFormat.RGBA32323232F: { var f = (float*)p; f[0] = c.x; f[1] = c.y; f[2] = c.z; f[3] = c.w; break; }
			case ImageFormat.RGBA1010102: *(uint*)p = U10( c.x ) | U10( c.y ) << 10 | U10( c.z ) << 20 | (uint)(Math.Clamp( c.w, 0f, 1f ) * 3f + 0.5f) << 30; break;
			case ImageFormat.BGRA1010102: *(uint*)p = U10( c.z ) | U10( c.y ) << 10 | U10( c.x ) << 20 | (uint)(Math.Clamp( c.w, 0f, 1f ) * 3f + 0.5f) << 30; break;
		}
	}
}

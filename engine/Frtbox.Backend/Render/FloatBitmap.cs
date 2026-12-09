using System;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Render;

// Pixels are kept linear, as native's: sRGB buffers are decoded on load and encoded on write; alpha is never touched
internal sealed unsafe class FloatBitmap : NativeObject, IFloatBitMap_t
{
	int width, height, depth = 1;
	float[] pixels = [];

	public FloatBitmap( int width, int height ) => Init( width, height, 1 );

	void Init( int w, int h, int d )
	{
		width = Math.Max( w, 0 );
		height = Math.Max( h, 0 );
		depth = Math.Max( d, 1 );
		pixels = new float[(long)width * height * depth * 4];
	}

	int Index( int x, int y, int z ) => ((z * height + y) * width + x) * 4;

	void IFloatBitMap_t.Delete() => Free();
	void IFloatBitMap_t.Init( int nWidth, int nHeight, int d ) => Init( nWidth, nHeight, d );
	void IFloatBitMap_t.Shutdown() => Init( 0, 0, 1 );
	int IFloatBitMap_t.Width() => width;
	int IFloatBitMap_t.Height() => height;
	int IFloatBitMap_t.Depth() => depth;

	void IFloatBitMap_t.LoadFromBuffer( IntPtr data, int size, ImageFormat format, FBMGammaType_t gamma )
	{
		var pixel = ImageConversion.PixelSize( format );
		if ( data == IntPtr.Zero || pixel == 0 ) return;
		var count = Math.Min( (long)width * height * depth, size / pixel );
		var srgb = gamma == FBMGammaType_t.FBM_GAMMA_SRGB;
		var from = (byte*)data;
		for ( long i = 0; i < count; i++ )
		{
			var c = ImageConversion.Read( from + i * pixel, format );
			pixels[i * 4] = srgb ? ToLinear( c.x ) : c.x;
			pixels[i * 4 + 1] = srgb ? ToLinear( c.y ) : c.y;
			pixels[i * 4 + 2] = srgb ? ToLinear( c.z ) : c.z;
			pixels[i * 4 + 3] = c.w;
		}
	}

	// Found where native's file system searched, and decoded by what the file is
	bool IFloatBitMap_t.LoadFromFile( string filename, FBMGammaType_t gamma )
	{
		if ( (System.IO.Path.IsPathFullyQualified( filename ?? "" ) ? filename : Resources.ResourceRoots.Resolve( filename )) is not { } path ) return false;
		byte[] data;
		try { data = System.IO.File.ReadAllBytes( path ); }
		catch ( Exception e ) when ( e is System.IO.IOException or UnauthorizedAccessException ) { return false; }

		var self = (IFloatBitMap_t)this;
		var loaded = System.IO.Path.GetExtension( path ).ToLowerInvariant() switch
		{
			".tga" => self.LoadFromInMemoryTGA( data ) || self.LoadFromInMemoryEXR( data ),
			".pfm" => self.LoadFromInMemoryPFM( data ),
			_ => self.LoadFromInMemoryEXR( data ),
		};
		if ( !loaded || gamma != FBMGammaType_t.FBM_GAMMA_SRGB ) return loaded;
		for ( long i = 0; i < pixels.LongLength; i += 4 )
			(pixels[i], pixels[i + 1], pixels[i + 2]) = (ToLinear( pixels[i] ), ToLinear( pixels[i + 1] ), ToLinear( pixels[i + 2] ));
		return true;
	}

	// The resources module's decoder reads any image it knows, not only EXR
	bool IFloatBitMap_t.LoadFromInMemoryEXR( ReadOnlySpan<byte> data )
	{
		if ( data.IsEmpty || BlockDecoding.Exr?.Invoke( data, out var w, out var h ) is not { } rgba || w < 1 || h < 1 || rgba.Length < (long)w * h * 4 ) return false;
		Init( w, h, 1 );
		rgba.AsSpan( 0, pixels.Length ).CopyTo( pixels );
		return true;
	}

	bool IFloatBitMap_t.LoadFromInMemoryPFM( ReadOnlySpan<byte> data )
	{
		int at = 0;
		static bool Space( byte b ) => b is 32 or 9 or 10 or 13;
		string Token( ReadOnlySpan<byte> d )
		{
			while ( at < d.Length && Space( d[at] ) ) at++;
			int start = at;
			while ( at < d.Length && !Space( d[at] ) ) at++;
			return System.Text.Encoding.ASCII.GetString( d[start..at] );
		}

		var magic = Token( data );
		if ( magic is not ("PF" or "Pf") ) return false;
		if ( !int.TryParse( Token( data ), out var w ) || !int.TryParse( Token( data ), out var h ) || w < 1 || h < 1 ) return false;
		if ( !float.TryParse( Token( data ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale ) || scale == 0 ) return false;
		at++; // the single whitespace character before the data

		var channels = magic == "PF" ? 3 : 1;
		long needed = (long)w * h * channels * 4;
		if ( (long)w * h > int.MaxValue / 4 || at + needed > data.Length ) return false;

		var little = scale < 0;
		Init( w, h, 1 );
		var floats = data.Slice( at, (int)needed );
		for ( int row = 0; row < h; row++ )
		{
			var y = h - 1 - row;
			for ( int x = 0; x < w; x++ )
			{
				var i = Index( x, y, 0 );
				for ( int c = 0; c < 3; c++ )
				{
					var source = floats.Slice( ((row * w + x) * channels + (channels == 3 ? c : 0)) * 4, 4 );
					pixels[i + c] = little ? System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian( source ) : System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian( source );
				}
				pixels[i + 3] = 1;
			}
		}

		return true;
	}

	bool IFloatBitMap_t.LoadFromInMemoryTGA( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 18 ) return false;
		int type = data[2], w = data[12] | data[13] << 8, h = data[14] | data[15] << 8, bits = data[16];
		var grey = type is 3 or 11;
		var rle = type is 10 or 11;
		if ( type is not (2 or 3 or 10 or 11) || data[1] != 0 || w == 0 || h == 0 ) return false;
		if ( grey ? bits != 8 : bits is not (24 or 32) ) return false;
		var bpp = bits / 8;
		var topDown = (data[17] & 0x20) != 0;
		var at = 18 + data[0];

		Init( w, h, 1 );
		long count = (long)w * h, i = 0;
		Span<byte> pixel = stackalloc byte[4];
		while ( i < count )
		{
			int run = 1;
			var repeat = false;
			if ( rle )
			{
				if ( at >= data.Length ) return false;
				var packet = data[at++];
				run = (packet & 0x7f) + 1;
				repeat = (packet & 0x80) != 0;
			}

			for ( int n = 0; n < run && i < count; n++, i++ )
			{
				if ( !repeat || n == 0 )
				{
					if ( at + bpp > data.Length ) return false;
					data.Slice( at, bpp ).CopyTo( pixel );
					at += bpp;
				}

				long x = i % w, y = i / w;
				var o = Index( (int)x, (int)(topDown ? y : h - 1 - y), 0 );
				if ( grey ) pixels[o] = pixels[o + 1] = pixels[o + 2] = pixel[0] / 255f;
				else
				{
					pixels[o] = pixel[2] / 255f;
					pixels[o + 1] = pixel[1] / 255f;
					pixels[o + 2] = pixel[0] / 255f;
				}
				pixels[o + 3] = bpp == 4 ? pixel[3] / 255f : 1;
			}
		}

		return true;
	}

	bool IFloatBitMap_t.WriteToBuffer( IntPtr pBuffer, int nBufSize, ImageFormat fmt, bool bLowQualityFastCompile, bool bIsSrgb, uint nFlags )
	{
		if ( fmt == ImageFormat.BC7 ) return WriteBc7( (byte*)pBuffer, nBufSize, bIsSrgb );
		var pixel = ImageConversion.PixelSize( fmt );
		var count = (long)width * height * depth;
		if ( pBuffer == IntPtr.Zero || pixel == 0 || nBufSize < count * pixel ) return false;
		var to = (byte*)pBuffer;
		for ( long i = 0; i < count; i++ )
		{
			float r = pixels[i * 4], g = pixels[i * 4 + 1], b = pixels[i * 4 + 2];
			if ( bIsSrgb ) (r, g, b) = (ToSrgb( r ), ToSrgb( g ), ToSrgb( b ));
			ImageConversion.Write( to + i * pixel, fmt, new Vector4( r, g, b, pixels[i * 4 + 3] ) );
		}

		return true;
	}

	// Weighted for sight when sRGB, evenly for data, as the texture importer compresses
	bool WriteBc7( byte* to, int size, bool srgb )
	{
		if ( BlockDecoding.EncodeBc7 is not { } encode || to is null || depth != 1 || width == 0 || height == 0 ) return false;
		var rgba = new byte[(long)width * height * 4];
		fixed ( byte* bytes = rgba )
		{
			for ( long i = 0; i < (long)width * height; i++ )
			{
				float r = pixels[i * 4], g = pixels[i * 4 + 1], b = pixels[i * 4 + 2];
				if ( srgb ) (r, g, b) = (ToSrgb( r ), ToSrgb( g ), ToSrgb( b ));
				ImageConversion.Write( bytes + i * 4, ImageFormat.RGBA8888, new Vector4( r, g, b, pixels[i * 4 + 3] ) );
			}
		}

		var blocks = encode( rgba, width, height, srgb );
		if ( blocks is null || blocks.Length > size ) return false;
		blocks.CopyTo( new Span<byte>( to, size ) );
		return true;
	}

	static float ToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );
	static float ToSrgb( float c ) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow( c, 1 / 2.4f ) - 0.055f;

	float IFloatBitMap_t.Pixel( int x, int y, int z, int comp ) => pixels[Index( x, y, z ) + comp];

	float IFloatBitMap_t.PixelClamped( int x, int y, int z, int comp )
		=> pixels[Index( Math.Clamp( x, 0, width - 1 ), Math.Clamp( y, 0, height - 1 ), Math.Clamp( z, 0, depth - 1 ) ) + comp];

	float IFloatBitMap_t.PixelWrapped( int x, int y, int z, int comp )
		=> pixels[Index( Wrap( x, width ), Wrap( y, height ), Wrap( z, depth ) ) + comp];

	static int Wrap( int v, int n ) => ((v % n) + n) % n;

	float IFloatBitMap_t.Alpha( int x, int y, int z ) => pixels[Index( x, y, z ) + 3];

	global::Vector3 IFloatBitMap_t.RGBPixelAsVector( int nX, int nY, int nZ )
	{
		var i = Index( nX, nY, nZ );
		return new global::Vector3( pixels[i], pixels[i + 1], pixels[i + 2] );
	}

	void IFloatBitMap_t.SetChannel( int nComponent, float flValue )
	{
		for ( int i = nComponent; i < pixels.Length; i += 4 ) pixels[i] = flValue;
	}

	void Remap( int newWidth, int newHeight, Func<int, int, (int X, int Y)> source )
	{
		var result = new float[(long)newWidth * newHeight * depth * 4];
		for ( int z = 0; z < depth; z++ )
			for ( int y = 0; y < newHeight; y++ )
				for ( int x = 0; x < newWidth; x++ )
				{
					var (sx, sy) = source( x, y );
					Array.Copy( pixels, Index( sx, sy, z ), result, ((z * newHeight + y) * newWidth + x) * 4, 4 );
				}

		(pixels, width, height) = (result, newWidth, newHeight);
	}

	void IFloatBitMap_t.Rotate90DegreesCW() { var h = height; Remap( height, width, ( x, y ) => (y, h - 1 - x) ); }
	void IFloatBitMap_t.Rotate90DegreesCCW() { var w = width; Remap( height, width, ( x, y ) => (w - 1 - y, x) ); }
	void IFloatBitMap_t.Rotate180Degrees() { int w = width, h = height; Remap( w, h, ( x, y ) => (w - 1 - x, h - 1 - y) ); }
	void IFloatBitMap_t.MirrorHorizontally() { var w = width; Remap( w, height, ( x, y ) => (w - 1 - x, y) ); }
	void IFloatBitMap_t.MirrorVertically() { var h = height; Remap( width, h, ( x, y ) => (x, h - 1 - y) ); }

	void IFloatBitMap_t.Resize2D( int nNewWidth, int nNewHeight, bool bClamp )
	{
		if ( nNewWidth <= 0 || nNewHeight <= 0 || width == 0 || height == 0 ) return;
		var result = new float[(long)nNewWidth * nNewHeight * depth * 4];
		int At( int v, int n ) => bClamp ? Math.Clamp( v, 0, n - 1 ) : Wrap( v, n );
		for ( int z = 0; z < depth; z++ )
			for ( int y = 0; y < nNewHeight; y++ )
				for ( int x = 0; x < nNewWidth; x++ )
				{
					float fx = (x + 0.5f) * width / nNewWidth - 0.5f, fy = (y + 0.5f) * height / nNewHeight - 0.5f;
					int x0 = (int)MathF.Floor( fx ), y0 = (int)MathF.Floor( fy );
					float tx = fx - x0, ty = fy - y0;
					for ( int c = 0; c < 4; c++ )
					{
						float a = pixels[Index( At( x0, width ), At( y0, height ), z ) + c], b = pixels[Index( At( x0 + 1, width ), At( y0, height ), z ) + c];
						float d = pixels[Index( At( x0, width ), At( y0 + 1, height ), z ) + c], e = pixels[Index( At( x0 + 1, width ), At( y0 + 1, height ), z ) + c];
						result[((z * nNewHeight + y) * nNewWidth + x) * 4 + c] = (a + (b - a) * tx) * (1 - ty) + (d + (e - d) * tx) * ty;
					}
				}

		(pixels, width, height) = (result, nNewWidth, nNewHeight);
	}
}

internal sealed class FloatBitmapFactory : IFloatBitMap_tStatic
{
	IFloatBitMap_t IFloatBitMap_tStatic.Create() => new FloatBitmap( 0, 0 );
	IFloatBitMap_t IFloatBitMap_tStatic.Create( int width, int height ) => new FloatBitmap( width, height );
}

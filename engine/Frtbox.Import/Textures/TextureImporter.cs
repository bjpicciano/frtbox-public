using System.Numerics;
using System.Runtime.InteropServices;
using Frtbox.Assets;
using Frtbox.Assets.Materials;
using Frtbox.Import.Native;

namespace Frtbox.Import.Textures;

public enum TextureKind
{
	Color,
	Linear,
	Normal,
	Hdr,
}

public enum TextureFormat
{
	Rgba8,
	Rgba16Float,
	Rgba32Float,
	Bc7,
	Bc6h,
}

public sealed record TextureImportSettings
{
	public TextureKind Kind { get; init; } = TextureKind.Color;
	// s&box's sky layout: centre column +X, top row up.
	public bool Cube { get; init; }
	public int CubeSize { get; init; }
	public bool Mipmaps { get; init; } = true;
	public bool Compress { get; init; } = true;

	public static TextureImportSettings For( MaterialTextureRole role ) => role switch
	{
		MaterialTextureRole.Color or MaterialTextureRole.Detail or MaterialTextureRole.Specular or MaterialTextureRole.TintLookup => new() { Kind = TextureKind.Color },
		MaterialTextureRole.Normal or MaterialTextureRole.NormalDetail or MaterialTextureRole.BentNormal => new() { Kind = TextureKind.Normal },
		_ => new() { Kind = TextureKind.Linear },
	};

	public bool IsFloat => Kind == TextureKind.Hdr || ( Cube && Kind != TextureKind.Color );

	public TextureFormat TargetFormat => IsFloat ? TextureFormat.Rgba16Float : Compress && BlockCompression.Available ? TextureFormat.Bc7 : TextureFormat.Rgba8;

	public string Key => $"{Kind}|cube={Cube}|{CubeSize}|mips={Mipmaps}|{TargetFormat}|max={ImageHeader.MaxSide},{ImageHeader.MaxPanoramaWidth}";
}

// Cube faces in the order +X, −X, +Y, −Y, +Z, −Z.
public sealed class TextureData
{
	public int Width { get; init; }
	public int Height { get; init; }
	// A volume's slices; 1 otherwise
	public int Depth { get; init; } = 1;
	// The mips its file gives (a DDS), where they aren't made here; 0 is the whole chain
	public int Levels { get; init; }
	public TextureFormat Format { get; init; }
	public bool HasMipmaps { get; init; }
	public bool IsCube { get; init; }
	public TextureKind Kind { get; init; }
	public bool HasAlpha { get; init; }
	public List<byte[]> Layers { get; init; } = [];
	public List<string> Warnings { get; init; } = [];
	public bool IsError { get; init; }

	// Its sprite sheet, read from its .vtex each time rather than kept with its pixels in the import cache.
	public IReadOnlyList<TextureSequenceFrames> Sequences { get; set; } = [];

	public long ByteSize => Layers.Sum( x => (long)x.Length );

	public bool IsCompressed => Format is TextureFormat.Bc7 or TextureFormat.Bc6h;

	public int MipCount => !HasMipmaps ? 1 : Levels > 0 ? Levels : MipLevels( Width, Height );

	public int MipBytes( int mip ) => ImageBytes( Math.Max( Width >> mip, 1 ), Math.Max( Height >> mip, 1 ), Format ) * Math.Max( Depth >> mip, 1 );

	public int MipOffset( int mip )
	{
		int at = 0;
		for ( int i = 0; i < mip; i++ ) at += MipBytes( i );
		return at;
	}

	public static int MipLevels( int width, int height ) => 1 + (int)Math.Floor( Math.Log2( Math.Max( 1, Math.Max( width, height ) ) ) );

	public static int ImageBytes( int width, int height, TextureFormat format ) => format switch
	{
		TextureFormat.Rgba8 => width * height * 4,
		TextureFormat.Rgba16Float => width * height * 8,
		TextureFormat.Rgba32Float => width * height * 16,
		_ => Math.Max( 1, ( width + 3 ) / 4 ) * Math.Max( 1, ( height + 3 ) / 4 ) * 16,
	};
}

public sealed class ImagePixels
{
	public int Width { get; }
	public int Height { get; }
	public byte[]? Bytes { get; }
	public float[]? Floats { get; }
	public bool IsFloat => Floats is not null;

	ImagePixels( int width, int height, byte[]? bytes, float[]? floats )
	{
		Width = width;
		Height = height;
		Bytes = bytes;
		Floats = floats;
	}

	public static ImagePixels FromRgba8( int width, int height, byte[] rgba )
	{
		if ( width < 1 || height < 1 || rgba.Length < width * height * 4 ) throw new ArgumentException( $"{width}x{height} RGBA needs {width * height * 4} bytes, given {rgba.Length}" );
		return new ImagePixels( width, height, rgba, null );
	}

	public static ImagePixels FromFloats( int width, int height, float[] rgba )
	{
		if ( width < 1 || height < 1 || rgba.Length < width * height * 4 ) throw new ArgumentException( $"{width}x{height} RGBA needs {width * height * 4} floats, given {rgba.Length}" );
		return new ImagePixels( width, height, null, rgba );
	}

	public float[] ToFloats()
	{
		if ( Floats is not null ) return Floats;
		var f = new float[Width * Height * 4];
		for ( int i = 0; i < f.Length; i++ ) f[i] = Bytes![i] / 255f;
		return f;
	}

	public byte[] ToBytes()
	{
		if ( Bytes is not null ) return Bytes;
		var b = new byte[Width * Height * 4];
		for ( int i = 0; i < b.Length; i++ ) b[i] = ToByte( Floats![i] );
		return b;
	}

	internal static byte ToByte( float v ) => (byte)Math.Clamp( (int)MathF.Round( v * 255 ), 0, 255 );
}

public static class TextureImporter
{
	public static readonly IReadOnlySet<string> Extensions = new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { "png", "jpg", "jpeg", "tga", "bmp", "psd", "gif", "exr", "hdr" };

	public static TextureData Import( byte[] file, string extension, TextureImportSettings settings, string? fullPath = null )
	{
		if ( ImageHeader.Refusal( file, extension ) is { } refusal ) throw new InvalidDataException( refusal );
		var image = Decode( file, extension );
		if ( (long)image.Width * image.Height > ImageHeader.MaxDecodedPixels ) throw new InvalidDataException( $"the image is {image.Width}x{image.Height}, more than the {ImageHeader.MaxDecodedPixels:N0} pixels allowed" );
		return Process( image, settings );
	}

	/// <summary>The images of a sprite sheet as one texture (<see cref="TextureSheetLayout.Pack"/>).</summary>
	public static TextureData ImportSheet( IReadOnlyList<(byte[] File, string Extension)> images, TextureImportSettings settings )
	{
		var decoded = new List<ImagePixels>();
		foreach ( var (file, extension) in images )
		{
			if ( ImageHeader.Refusal( file, extension ) is { } refusal ) throw new InvalidDataException( refusal );
			decoded.Add( Decode( file, extension ) );
		}

		var packed = TextureSheetLayout.Pack( decoded );
		if ( (long)packed.Width * packed.Height > ImageHeader.MaxDecodedPixels ) throw new InvalidDataException( $"the sheet's images make {packed.Width}x{packed.Height}, more than the {ImageHeader.MaxDecodedPixels:N0} pixels allowed" );
		return Process( packed, settings );
	}

	public static TextureData ErrorTexture( TextureImportSettings settings, string reason )
	{
		const int n = 8;
		var data = new byte[n * n * 4];
		for ( int y = 0; y < n; y++ )
			for ( int x = 0; x < n; x++ )
			{
				byte[] c = settings.Kind switch
				{
					TextureKind.Normal => [128, 128, 255, 255],
					TextureKind.Linear => [255, 255, 255, 255],
					TextureKind.Hdr => [255, 0, 255, 255],
					_ => ( x + y ) % 2 == 0 ? [255, 0, 255, 255] : [0, 0, 0, 255],
				};
				c.CopyTo( data, ( y * n + x ) * 4 );
			}
		return new TextureData
		{
			Width = n,
			Height = n,
			Format = TextureFormat.Rgba8,
			Kind = settings.Kind,
			IsCube = settings.Cube,
			Layers = settings.Cube ? [.. Enumerable.Range( 0, 6 ).Select( _ => (byte[])data.Clone() )] : [data],
			Warnings = [reason],
			IsError = true,
		};
	}

	public static unsafe ImagePixels Decode( byte[] file, string extension )
	{
		if ( extension == "webp" ) throw new InvalidDataException( "WebP is not supported; save the image as PNG or TGA" );
		if ( file.Length == 0 ) throw new InvalidDataException( $"the .{extension} file is empty" );
		AssetLib.EnsureLoaded();
		var error = stackalloc byte[256];
		void* pixels;
		int width, height, isFloat;
		fixed ( byte* data = file )
			pixels = AssetLib.frt_image_load( data, file.Length, out width, out height, out _, out isFloat, error, 256 );
		if ( pixels is null ) throw new InvalidDataException( $"the .{extension} image could not be decoded ({AssetLib.Utf8( (nint)error )})" );
		try
		{
			long count = (long)width * height * 4;
			if ( width < 1 || height < 1 || count > ImageHeader.MaxDecodedPixels * 4 ) throw new InvalidDataException( $"the .{extension} image decodes as {width}x{height}" );
			if ( isFloat != 0 ) return ImagePixels.FromFloats( width, height, new ReadOnlySpan<float>( pixels, (int)count ).ToArray() );
			return ImagePixels.FromRgba8( width, height, new ReadOnlySpan<byte>( pixels, (int)count ).ToArray() );
		}
		finally
		{
			AssetLib.frt_image_free( pixels );
		}
	}

	public static TextureData Process( ImagePixels image, TextureImportSettings settings )
	{
		var warnings = new List<string>();
		int maxSide = settings.Cube ? ImageHeader.MaxPanoramaWidth : ImageHeader.MaxSide;
		if ( image.Width > maxSide || image.Height > maxSide )
		{
			float f = (float)maxSide / Math.Max( image.Width, image.Height );
			int w = Math.Max( 4, (int)( image.Width * f ) / 4 * 4 ), h = Math.Max( 4, (int)( image.Height * f ) / 4 * 4 );
			warnings.Add( $"{image.Width}x{image.Height} is larger than {maxSide} on a side; downscaled to {w}x{h}" );
			image = Resize( image, w, h );
		}

		if ( settings.Cube )
		{
			var faces = CubeFaces( image, settings.CubeSize );
			var faceSettings = settings with { Cube = false, Kind = settings.Kind == TextureKind.Color ? TextureKind.Color : TextureKind.Hdr };
			var layers = faces.Select( face => Finish( face, faceSettings ) ).ToList();
			return new TextureData { Width = faces[0].Width, Height = faces[0].Height, Format = faceSettings.TargetFormat, HasMipmaps = settings.Mipmaps, IsCube = true, Kind = settings.Kind, Layers = layers, Warnings = warnings };
		}

		return new TextureData
		{
			Width = image.Width,
			Height = image.Height,
			Format = settings.TargetFormat,
			HasMipmaps = settings.Mipmaps,
			Kind = settings.Kind,
			HasAlpha = HasAlpha( image ),
			Layers = [Finish( image, settings )],
			Warnings = warnings,
		};
	}

	static bool HasAlpha( ImagePixels image )
	{
		if ( image.Bytes is { } b )
		{
			for ( int i = 3; i < b.Length; i += 4 ) if ( b[i] < 255 ) return true;
			return false;
		}
		var f = image.Floats!;
		for ( int i = 3; i < f.Length; i += 4 ) if ( f[i] < 1 ) return true;
		return false;
	}

	static byte[] Finish( ImagePixels image, TextureImportSettings settings )
	{
		int levels = settings.Mipmaps ? TextureData.MipLevels( image.Width, image.Height ) : 1;
		if ( settings.IsFloat )
		{
			var mips = new List<float[]> { image.ToFloats() };
			int w = image.Width, h = image.Height;
			for ( int i = 1; i < levels; i++ )
			{
				mips.Add( HalveFloats( mips[^1], w, h ) );
				w = Math.Max( w >> 1, 1 );
				h = Math.Max( h >> 1, 1 );
			}
			var bytes = new byte[mips.Sum( m => m.Length * 2 )];
			var halves = MemoryMarshal.Cast<byte, Half>( bytes.AsSpan() );
			int at = 0;
			foreach ( var m in mips )
				for ( int i = 0; i < m.Length; i++ ) halves[at++] = (Half)m[i];
			return bytes;
		}
		else
		{
			var mips = new List<byte[]> { image.ToBytes() };
			int w = image.Width, h = image.Height;
			for ( int i = 1; i < levels; i++ )
			{
				mips.Add( HalveBytes( mips[^1], w, h, settings.Kind ) );
				w = Math.Max( w >> 1, 1 );
				h = Math.Max( h >> 1, 1 );
			}
			if ( settings.TargetFormat == TextureFormat.Bc7 ) return BlockCompression.EncodeMips( mips, image.Width, image.Height, perceptual: settings.Kind == TextureKind.Color );
			if ( mips.Count == 1 ) return mips[0];
			var bytes = new byte[mips.Sum( m => m.Length )];
			int at = 0;
			foreach ( var m in mips )
			{
				m.CopyTo( bytes, at );
				at += m.Length;
			}
			return bytes;
		}
	}

	static readonly float[] SrgbToLinear = Enumerable.Range( 0, 256 ).Select( i =>
	{
		float c = i / 255f;
		return c <= 0.04045f ? c / 12.92f : MathF.Pow( ( c + 0.055f ) / 1.055f, 2.4f );
	} ).ToArray();

	const int LinearSteps = 4096;

	static readonly byte[] LinearToSrgb = Enumerable.Range( 0, LinearSteps + 1 ).Select( i =>
	{
		float l = i / (float)LinearSteps;
		float c = l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow( l, 1 / 2.4f ) - 0.055f;
		return ImagePixels.ToByte( c );
	} ).ToArray();

	// sRGB colour averaged in linear light, normals renormalised.
	static byte[] HalveBytes( byte[] src, int width, int height, TextureKind kind )
	{
		int w = Math.Max( width >> 1, 1 ), h = Math.Max( height >> 1, 1 );
		var dst = new byte[w * h * 4];
		for ( int y = 0; y < h; y++ )
		{
			int y0 = Math.Min( y * 2, height - 1 ), y1 = Math.Min( y * 2 + 1, height - 1 );
			for ( int x = 0; x < w; x++ )
			{
				int x0 = Math.Min( x * 2, width - 1 ), x1 = Math.Min( x * 2 + 1, width - 1 );
				int a = ( y0 * width + x0 ) * 4, b = ( y0 * width + x1 ) * 4, c = ( y1 * width + x0 ) * 4, d = ( y1 * width + x1 ) * 4;
				int o = ( y * w + x ) * 4;
				if ( kind == TextureKind.Color )
				{
					for ( int ch = 0; ch < 3; ch++ )
					{
						float l = ( SrgbToLinear[src[a + ch]] + SrgbToLinear[src[b + ch]] + SrgbToLinear[src[c + ch]] + SrgbToLinear[src[d + ch]] ) * 0.25f;
						dst[o + ch] = LinearToSrgb[(int)MathF.Round( Math.Clamp( l, 0, 1 ) * LinearSteps )];
					}
				}
				else
				{
					for ( int ch = 0; ch < 3; ch++ ) dst[o + ch] = (byte)( ( src[a + ch] + src[b + ch] + src[c + ch] + src[d + ch] + 2 ) >> 2 );
				}
				dst[o + 3] = (byte)( ( src[a + 3] + src[b + 3] + src[c + 3] + src[d + 3] + 2 ) >> 2 );
				if ( kind == TextureKind.Normal )
				{
					var n = new Vector3( dst[o], dst[o + 1], dst[o + 2] ) / 127.5f - Vector3.One;
					if ( n.LengthSquared() > 1e-8f ) n = Vector3.Normalize( n );
					else n = Vector3.UnitZ;
					dst[o] = ImagePixels.ToByte( n.X * 0.5f + 0.5f );
					dst[o + 1] = ImagePixels.ToByte( n.Y * 0.5f + 0.5f );
					dst[o + 2] = ImagePixels.ToByte( n.Z * 0.5f + 0.5f );
				}
			}
		}
		return dst;
	}

	static float[] HalveFloats( float[] src, int width, int height )
	{
		int w = Math.Max( width >> 1, 1 ), h = Math.Max( height >> 1, 1 );
		var dst = new float[w * h * 4];
		for ( int y = 0; y < h; y++ )
		{
			int y0 = Math.Min( y * 2, height - 1 ), y1 = Math.Min( y * 2 + 1, height - 1 );
			for ( int x = 0; x < w; x++ )
			{
				int x0 = Math.Min( x * 2, width - 1 ), x1 = Math.Min( x * 2 + 1, width - 1 );
				int a = ( y0 * width + x0 ) * 4, b = ( y0 * width + x1 ) * 4, c = ( y1 * width + x0 ) * 4, d = ( y1 * width + x1 ) * 4;
				int o = ( y * w + x ) * 4;
				for ( int ch = 0; ch < 4; ch++ ) dst[o + ch] = ( src[a + ch] + src[b + ch] + src[c + ch] + src[d + ch] ) * 0.25f;
			}
		}
		return dst;
	}

	public static ImagePixels Resize( ImagePixels image, int width, int height )
	{
		var (xs, xw) = Coverage( image.Width, width );
		var (ys, yw) = Coverage( image.Height, height );
		int sw = image.Width;
		var floats = image.Floats;
		var bytes = image.Bytes;
		var outF = floats is null ? null : new float[width * height * 4];
		var outB = bytes is null ? null : new byte[width * height * 4];
		Span<float> sum = stackalloc float[4];
		for ( int y = 0; y < height; y++ )
		{
			for ( int x = 0; x < width; x++ )
			{
				sum.Clear();
				float total = 0;
				for ( int j = 0; j < ys[y].Length; j++ )
					for ( int i = 0; i < xs[x].Length; i++ )
					{
						float wgt = yw[y][j] * xw[x][i];
						int s = ( ys[y][j] * sw + xs[x][i] ) * 4;
						for ( int ch = 0; ch < 4; ch++ ) sum[ch] += wgt * ( floats is not null ? floats[s + ch] : bytes![s + ch] );
						total += wgt;
					}
				int o = ( y * width + x ) * 4;
				for ( int ch = 0; ch < 4; ch++ )
				{
					float v = sum[ch] / total;
					if ( outF is not null ) outF[o + ch] = v;
					else outB![o + ch] = (byte)Math.Clamp( (int)MathF.Round( v ), 0, 255 );
				}
			}
		}
		return outF is not null ? ImagePixels.FromFloats( width, height, outF ) : ImagePixels.FromRgba8( width, height, outB! );
	}

	static (int[][] Index, float[][] Weight) Coverage( int from, int to )
	{
		var index = new int[to][];
		var weight = new float[to][];
		double scale = (double)from / to;
		for ( int i = 0; i < to; i++ )
		{
			double start = i * scale, end = Math.Min( from, ( i + 1 ) * scale );
			int first = (int)Math.Floor( start ), last = Math.Max( first, (int)Math.Ceiling( end ) - 1 );
			index[i] = new int[last - first + 1];
			weight[i] = new float[last - first + 1];
			for ( int s = first; s <= last; s++ )
			{
				index[i][s - first] = Math.Min( s, from - 1 );
				weight[i][s - first] = (float)Math.Max( 1e-6, Math.Min( end, s + 1 ) - Math.Max( start, s ) );
			}
		}
		return (index, weight);
	}

	public static TextureData Constant( ReadOnlySpan<float> rgba, TextureKind kind )
	{
		var c = new byte[4];
		for ( int i = 0; i < 4; i++ ) c[i] = ImagePixels.ToByte( i < rgba.Length ? rgba[i] : i == 3 ? 1 : 0 );
		var data = new byte[4 * 4 * 4];
		for ( int i = 0; i < 16; i++ ) c.CopyTo( data, i * 4 );
		return new TextureData { Width = 4, Height = 4, Format = TextureFormat.Rgba8, Kind = kind, HasAlpha = c[3] < 255, Layers = [data] };
	}

	// Vulkan's cube face table in s&box axes, as the shaders sample cubes with world directions as they are (TexCube).
	public static ImagePixels[] CubeFaces( ImagePixels panorama, int size )
	{
		var src = panorama.ToFloats();
		int w = panorama.Width, h = panorama.Height;
		if ( size <= 0 ) size = Math.Clamp( h / 2, 4, 1024 );
		size = ( size + 3 ) / 4 * 4;
		var faces = new ImagePixels[6];
		for ( int f = 0; f < 6; f++ )
		{
			var face = new float[size * size * 4];
			int faceIndex = f;
			for ( int y = 0; y < size; y++ )
			{
				for ( int x = 0; x < size; x++ )
				{
					float s = ( x + 0.5f ) / size * 2 - 1, t = ( y + 0.5f ) / size * 2 - 1;
					var uv = PanoramaUv( FaceDirection( faceIndex, s, t ) );
					var c = Bilinear( src, w, h, uv );
					int o = ( y * size + x ) * 4;
					face[o] = c.X;
					face[o + 1] = c.Y;
					face[o + 2] = c.Z;
					face[o + 3] = c.W;
				}
			}
			faces[f] = ImagePixels.FromFloats( size, size, face );
		}
		return faces;
	}

	public static Vector3 FaceDirection( int face, float s, float t ) => Vector3.Normalize( face switch
	{
		0 => new Vector3( 1, -t, -s ),
		1 => new Vector3( -1, -t, s ),
		2 => new Vector3( s, 1, t ),
		3 => new Vector3( s, -1, -t ),
		4 => new Vector3( s, -t, 1 ),
		_ => new Vector3( -s, -t, -1 ),
	} );

	// +X at the centre, turning right (toward −Y) moves right, +Z at the top row.
	public static Vector2 PanoramaUv( Vector3 sboxDirection )
	{
		var d = Vector3.Normalize( sboxDirection );
		float u = 0.5f - MathF.Atan2( d.Y, d.X ) / ( 2 * MathF.PI );
		float v = 0.5f - MathF.Asin( Math.Clamp( d.Z, -1, 1 ) ) / MathF.PI;
		return new Vector2( u, v );
	}

	static Vector4 Bilinear( float[] src, int w, int h, Vector2 uv )
	{
		float x = uv.X * w - 0.5f, y = Math.Clamp( uv.Y * h - 0.5f, 0, h - 1 );
		int x0 = (int)MathF.Floor( x ), y0 = (int)MathF.Floor( y );
		float fx = x - x0, fy = y - y0;
		int Wrap( int i ) => ( ( i % w ) + w ) % w;
		int y1 = Math.Min( y0 + 1, h - 1 );
		Vector4 At( int xx, int yy )
		{
			int o = ( yy * w + Wrap( xx ) ) * 4;
			return new Vector4( src[o], src[o + 1], src[o + 2], src[o + 3] );
		}
		return Vector4.Lerp( Vector4.Lerp( At( x0, y0 ), At( x0 + 1, y0 ), fx ), Vector4.Lerp( At( x0, y1 ), At( x0 + 1, y1 ), fx ), fy );
	}
}

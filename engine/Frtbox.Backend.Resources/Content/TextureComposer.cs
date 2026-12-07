#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using N = System.Numerics;
using System.Runtime.InteropServices;
using Borealis.Gpu;
using Borealis.Vulkan;
using Frtbox.Import.Textures;

namespace Frtbox.Backend.Resources.Content;

internal static class TextureComposer
{
	public sealed record Composed( int Width, int Height, Format Format, int Faces, byte[][] Mips );

	public delegate ImagePixels? ImageSource( string file );

	public static Composed Compose( VtexDefinition definition, ImageSource images, List<string> warnings )
	{
		bool hdr = definition.Format.Contains( "16F", StringComparison.OrdinalIgnoreCase ) || definition.Format.Contains( "32F", StringComparison.OrdinalIgnoreCase )
			|| definition.Format.Equals( "BC6H", StringComparison.OrdinalIgnoreCase );
		bool cube = definition.Type.Equals( "CUBE", StringComparison.OrdinalIgnoreCase );

		var decoded = new Dictionary<string, ImagePixels?>();
		foreach ( var input in definition.Inputs )
			decoded[input.Name] = Constant( input.File ) is null ? Load( images, input, warnings ) : null;
		// A float image (EXR, HDR) holds linear values whatever space its input declares (the sky's says Srgb)
		definition = new VtexDefinition
		{
			Inputs = [.. definition.Inputs.Select( i => decoded[i.Name] is { IsFloat: true } ? i with { Srgb = false } : i )],
			Channels = definition.Channels,
			Type = definition.Type,
			Format = definition.Format,
		};
		int width = 4, height = 4;
		var largest = decoded.Values.Where( p => p is not null ).OrderByDescending( p => (long)p!.Width * p.Height ).FirstOrDefault();
		if ( largest is not null ) (width, height) = (largest.Width, largest.Height);
		int max = cube ? ImageHeader.MaxPanoramaWidth : ImageHeader.MaxSide;
		if ( width > max || height > max )
		{
			float f = (float)max / Math.Max( width, height );
			(width, height) = (Math.Max( 4, (int)( width * f ) / 4 * 4 ), Math.Max( 4, (int)( height * f ) / 4 * 4 ));
			warnings.Add( $"downscaled to {width}x{height}, {max} at most on a side" );
		}

		var planes = new Dictionary<string, float[]>();
		foreach ( var input in definition.Inputs )
		{
			// The roughness inputs' Inverse processor packs them as they are: shaders read packed blue as roughness, and s&box draws a _rough texture's white (default.vmat's 0.708) rough
			planes[input.Name] = decoded[input.Name] is { } image ? Plane( image, width, height ) : Fill( Constant( input.File ) ?? [1, 1, 1, 1], width, height );
		}

		if ( cube )
		{
			int size = Math.Clamp( height / 2, 4, 1024 ) / 4 * 4;
			var cubes = planes.ToDictionary( p => p.Key, p => TextureImporter.CubeFaces( ImagePixels.FromFloats( width, height, p.Value ), size ) );
			var faces = new List<Composed>();
			for ( int f = 0; f < 6; f++ )
			{
				var facePlanes = cubes.ToDictionary( c => c.Key, c => c.Value[f].Floats! );
				faces.Add( Pack( definition, facePlanes, size, size, hdr ) );
			}
			var mips = new byte[faces[0].Mips.Length][];
			for ( int m = 0; m < mips.Length; m++ ) mips[m] = [.. faces.SelectMany( face => face.Mips[m] )];
			return faces[0] with { Faces = 6, Mips = mips };
		}

		return Pack( definition, planes, width, height, hdr );
	}

	static ImagePixels? Load( ImageSource images, VtexDefinition.Input input, List<string> warnings )
	{
		var image = images( input.File );
		if ( image is null ) warnings.Add( $"{input.Name}: {input.File} can't be read; white stands in" );
		return image;
	}

	internal static float[]? Constant( string file )
	{
		if ( file.Length == 0 || file[0] != '[' ) return null;
		var parts = file.Trim( '[', ']', ' ' ).Split( (char[])[' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries );
		var c = new float[] { 0, 0, 0, 1 };
		for ( int i = 0; i < Math.Min( 4, parts.Length ); i++ ) c[i] = float.TryParse( parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : 0;
		return c;
	}

	static float[] Fill( float[] c, int width, int height )
	{
		var plane = new float[width * height * 4];
		for ( int i = 0; i < plane.Length; i += 4 ) c.AsSpan( 0, 4 ).CopyTo( plane.AsSpan( i ) );
		return plane;
	}

	static float[] Plane( ImagePixels image, int width, int height )
	{
		if ( image.Width != width || image.Height != height ) image = Resample( image, width, height );
		return image.ToFloats();
	}

	static ImagePixels Resample( ImagePixels image, int width, int height )
	{
		if ( width <= image.Width && height <= image.Height ) return TextureImporter.Resize( image, width, height );
		var src = image.ToFloats();
		var dst = new float[width * height * 4];
		for ( int y = 0; y < height; y++ )
			for ( int x = 0; x < width; x++ )
			{
				float sx = Math.Clamp( ( x + 0.5f ) * image.Width / width - 0.5f, 0, image.Width - 1 ), sy = Math.Clamp( ( y + 0.5f ) * image.Height / height - 0.5f, 0, image.Height - 1 );
				int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min( x0 + 1, image.Width - 1 ), y1 = Math.Min( y0 + 1, image.Height - 1 );
				float fx = sx - x0, fy = sy - y0;
				for ( int c = 0; c < 4; c++ )
				{
					float a = src[( y0 * image.Width + x0 ) * 4 + c], b = src[( y0 * image.Width + x1 ) * 4 + c];
					float d = src[( y1 * image.Width + x0 ) * 4 + c], e = src[( y1 * image.Width + x1 ) * 4 + c];
					dst[( y * width + x ) * 4 + c] = ( a + ( b - a ) * fx ) * ( 1 - fy ) + ( d + ( e - d ) * fx ) * fy;
				}
			}
		return ImagePixels.FromFloats( width, height, dst );
	}

	enum Kind { Data, Color, Normal }

	static Composed Pack( VtexDefinition definition, Dictionary<string, float[]> planes, int width, int height, bool hdr )
	{
		var kinds = new Dictionary<string, Kind>();
		foreach ( var input in definition.Inputs )
		{
			bool normal = input.Processor.Contains( "Normal", StringComparison.OrdinalIgnoreCase )
				|| definition.Channels.Any( c => c.Algorithm.StartsWith( "HemiOct", StringComparison.OrdinalIgnoreCase ) && c.Inputs.Count > 0 && c.Inputs[0] == input.Name );
			kinds[input.Name] = normal ? Kind.Normal : input.Srgb ? Kind.Color : Kind.Data;
		}

		int levels = TextureData.MipLevels( width, height );
		var chains = planes.ToDictionary( p => p.Key, p => Chain( p.Value, width, height, levels, kinds.GetValueOrDefault( p.Key ) ) );
		bool srgb = !hdr && definition.Channels.Any( c => c.Srgb && c.Destination.Contains( 'r' ) );
		var format = hdr ? Format.RGBA16Float : srgb ? Format.RGBA8Srgb : Format.RGBA8Unorm;

		var mips = new byte[levels][];
		int w = width, h = height;
		for ( int level = 0; level < levels; level++ )
		{
			var output = new float[w * h * 4];
			for ( int i = 3; i < output.Length; i += 4 ) output[i] = 1;
			foreach ( var channel in definition.Channels ) Apply( channel, definition, chains, level, output, srgb );
			mips[level] = hdr ? Halves( output ) : Bytes( output );
			w = Math.Max( w >> 1, 1 );
			h = Math.Max( h >> 1, 1 );
		}
		return new Composed( width, height, format, 1, mips );
	}

	static void Apply( VtexDefinition.Channel channel, VtexDefinition definition, Dictionary<string, List<float[]>> chains, int level, float[] output, bool srgbFormat )
	{
		if ( channel.Inputs.Count == 0 || !chains.TryGetValue( channel.Inputs[0], out var first ) ) return;
		var src = first[level];
		var dst = channel.Destination.ToLowerInvariant();
		int pixels = output.Length / 4;

		if ( channel.Algorithm.StartsWith( "HemiOct", StringComparison.OrdinalIgnoreCase ) )
		{
			var roughness = channel.Inputs.Count > 1 && chains.TryGetValue( channel.Inputs[1], out var r ) ? r[level] : null;
			for ( int p = 0; p < pixels; p++ )
			{
				var n = new N.Vector3( src[p * 4], src[p * 4 + 1], src[p * 4 + 2] ) * 2 - N.Vector3.One;
				var (hx, hy) = HemiOctahedron( n );
				Write( output, p, dst, 0, hx );
				Write( output, p, dst, 1, hy );
				if ( dst.Length > 2 ) Write( output, p, dst, 2, roughness is null ? 1 : roughness[p * 4] );
			}
			return;
		}

		var input = definition.Find( channel.Inputs[0] );
		bool fromSrgb = input?.Srgb ?? false;
		var source = channel.Source.ToLowerInvariant();
		for ( int p = 0; p < pixels; p++ )
		{
			for ( int c = 0; c < dst.Length; c++ )
			{
				int from = c < source.Length ? "rgba".IndexOf( source[c] ) : c;
				float v = src[p * 4 + Math.Clamp( from, 0, 3 )];
				int to = "rgba".IndexOf( dst[c] );
				// Alpha is always linear
				if ( to < 3 && fromSrgb != channel.Srgb ) v = fromSrgb ? ToLinear( v ) : ToSrgb( v );
				if ( to < 3 && srgbFormat && !channel.Srgb ) v = ToSrgb( v );
				if ( to >= 0 ) output[p * 4 + to] = v;
			}
		}
	}

	static void Write( float[] output, int pixel, string dst, int index, float value )
	{
		if ( index >= dst.Length ) return;
		int to = "rgba".IndexOf( dst[index] );
		if ( to >= 0 ) output[pixel * 4 + to] = value;
	}

	internal static (float X, float Y) HemiOctahedron( System.Numerics.Vector3 n )
	{
		n.Z = MathF.Max( n.Z, 0 );
		float sum = MathF.Abs( n.X ) + MathF.Abs( n.Y ) + n.Z;
		if ( sum < 1e-6f ) return (0.50196f, 0.50196f);
		float px = n.X / sum, py = n.Y / sum;
		const float bias = 1.00392163f;
		return (Math.Clamp( ( px + py + bias ) * 0.5f, 0, 1 ), Math.Clamp( ( px - py + bias ) * 0.5f, 0, 1 ));
	}

	static List<float[]> Chain( float[] top, int width, int height, int levels, Kind kind )
	{
		var chain = new List<float[]> { top };
		int w = width, h = height;
		for ( int l = 1; l < levels; l++ )
		{
			chain.Add( Halve( chain[^1], w, h, kind ) );
			w = Math.Max( w >> 1, 1 );
			h = Math.Max( h >> 1, 1 );
		}
		return chain;
	}

	static float[] Halve( float[] src, int width, int height, Kind kind )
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
				for ( int ch = 0; ch < 4; ch++ )
				{
					if ( kind == Kind.Color && ch < 3 )
						dst[o + ch] = ToSrgb( ( ToLinear( src[a + ch] ) + ToLinear( src[b + ch] ) + ToLinear( src[c + ch] ) + ToLinear( src[d + ch] ) ) * 0.25f );
					else
						dst[o + ch] = ( src[a + ch] + src[b + ch] + src[c + ch] + src[d + ch] ) * 0.25f;
				}
				if ( kind == Kind.Normal )
				{
					var n = new N.Vector3( dst[o], dst[o + 1], dst[o + 2] ) * 2 - N.Vector3.One;
					n = n.LengthSquared() > 1e-8f ? N.Vector3.Normalize( n ) : N.Vector3.UnitZ;
					dst[o] = n.X * 0.5f + 0.5f;
					dst[o + 1] = n.Y * 0.5f + 0.5f;
					dst[o + 2] = n.Z * 0.5f + 0.5f;
				}
			}
		}
		return dst;
	}

	static float ToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( ( c + 0.055f ) / 1.055f, 2.4f );

	static float ToSrgb( float l ) => l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow( l, 1 / 2.4f ) - 0.055f;

	static byte[] Bytes( float[] values )
	{
		var bytes = new byte[values.Length];
		for ( int i = 0; i < values.Length; i++ ) bytes[i] = (byte)Math.Clamp( (int)MathF.Round( values[i] * 255 ), 0, 255 );
		return bytes;
	}

	static byte[] Halves( float[] values )
	{
		var bytes = new byte[values.Length * 2];
		var halves = MemoryMarshal.Cast<byte, Half>( bytes.AsSpan() );
		for ( int i = 0; i < values.Length; i++ ) halves[i] = (Half)values[i];
		return bytes;
	}
}

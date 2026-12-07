using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Frtbox.Import.Textures;

// Read so an absurd size is refused before it costs gigabytes: a few hundred bytes of PNG can declare 16384 × 16384.
public static partial class ImageHeader
{
	public const long MaxDecodedPixels = 8192L * 8192;

	public const int MaxSide = 8192;

	public const int MaxPanoramaWidth = 4096;

	public static (long Width, long Height)? TryReadSize( ReadOnlySpan<byte> file, string extension )
	{
		try
		{
			return extension switch
			{
				"png" => Png( file ),
				"jpg" or "jpeg" => Jpeg( file ),
				"tga" => file.Length >= 18 ? (BinaryPrimitives.ReadUInt16LittleEndian( file[12..] ), BinaryPrimitives.ReadUInt16LittleEndian( file[14..] )) : null,
				// A bottom-up BMP declares a negative height; int.MinValue is only absurd, not a crash.
				"bmp" => file.Length >= 26 && file[0] == 'B' && file[1] == 'M' ? (Math.Abs( (long)BinaryPrimitives.ReadInt32LittleEndian( file[18..] ) ), Math.Abs( (long)BinaryPrimitives.ReadInt32LittleEndian( file[22..] ) )) : null,
				"webp" => WebP( file ),
				"exr" => Exr( file ),
				"hdr" => Radiance( file ),
				_ => null,
			};
		}
		catch ( Exception e ) when ( e is ArgumentOutOfRangeException or IndexOutOfRangeException )
		{
			return null;
		}
	}

	public static string? Refusal( ReadOnlySpan<byte> file, string extension )
	{
		if ( TryReadSize( file, extension ) is not { } size ) return null;
		if ( size.Width <= 0 || size.Height <= 0 ) return $"the .{extension} header declares an empty image ({size.Width}x{size.Height})";
		// Each side alone first: their product can overflow.
		if ( size.Width > MaxDecodedPixels || size.Height > MaxDecodedPixels || size.Width * size.Height > MaxDecodedPixels ) return $"the .{extension} image declares {size.Width}x{size.Height}, more than the {MaxDecodedPixels:N0} pixels allowed";
		return null;
	}

	static (long, long)? Png( ReadOnlySpan<byte> f )
	{
		if ( f.Length < 24 || f[0] != 0x89 || f[1] != 'P' || f[12] != 'I' || f[13] != 'H' ) return null;
		return (BinaryPrimitives.ReadUInt32BigEndian( f[16..] ), BinaryPrimitives.ReadUInt32BigEndian( f[20..] ));
	}

	static (long, long)? Jpeg( ReadOnlySpan<byte> f )
	{
		if ( f.Length < 4 || f[0] != 0xFF || f[1] != 0xD8 ) return null;
		int i = 2;
		while ( i + 9 < f.Length )
		{
			if ( f[i] != 0xFF ) return null;
			byte marker = f[i + 1];
			if ( marker == 0xFF ) { i++; continue; }
			int length = BinaryPrimitives.ReadUInt16BigEndian( f[( i + 2 )..] );
			// Start of frame: C0..CF except C4 (DHT), C8 (JPG) and CC (DAC).
			if ( marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC )
				return (BinaryPrimitives.ReadUInt16BigEndian( f[( i + 7 )..] ), BinaryPrimitives.ReadUInt16BigEndian( f[( i + 5 )..] ));
			i += 2 + length;
		}
		return null;
	}

	static (long, long)? WebP( ReadOnlySpan<byte> f )
	{
		if ( f.Length < 30 || !f[..4].SequenceEqual( "RIFF"u8 ) || !f[8..12].SequenceEqual( "WEBP"u8 ) ) return null;
		var chunk = f[12..16];
		if ( chunk.SequenceEqual( "VP8X"u8 ) ) return (1 + ( f[24] | f[25] << 8 | f[26] << 16 ), 1 + ( f[27] | f[28] << 8 | f[29] << 16 ));
		if ( chunk.SequenceEqual( "VP8L"u8 ) )
		{
			uint bits = BinaryPrimitives.ReadUInt32LittleEndian( f[21..] );
			return ((int)( bits & 0x3FFF ) + 1, (int)( ( bits >> 14 ) & 0x3FFF ) + 1);
		}
		if ( chunk.SequenceEqual( "VP8 "u8 ) ) return (BinaryPrimitives.ReadUInt16LittleEndian( f[26..] ) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian( f[28..] ) & 0x3FFF);
		return null;
	}

	static (long, long)? Exr( ReadOnlySpan<byte> f )
	{
		if ( f.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian( f ) != 20000630 ) return null;
		int i = 8;
		while ( i < f.Length && f[i] != 0 )
		{
			int nameEnd = f[i..].IndexOf( (byte)0 );
			if ( nameEnd < 0 ) return null;
			var name = Encoding.ASCII.GetString( f.Slice( i, nameEnd ) );
			i += nameEnd + 1;
			int typeEnd = f[i..].IndexOf( (byte)0 );
			if ( typeEnd < 0 ) return null;
			i += typeEnd + 1;
			int size = BinaryPrimitives.ReadInt32LittleEndian( f[i..] );
			i += 4;
			if ( name == "dataWindow" && size == 16 )
			{
				int xMin = BinaryPrimitives.ReadInt32LittleEndian( f[i..] ), yMin = BinaryPrimitives.ReadInt32LittleEndian( f[( i + 4 )..] );
				int xMax = BinaryPrimitives.ReadInt32LittleEndian( f[( i + 8 )..] ), yMax = BinaryPrimitives.ReadInt32LittleEndian( f[( i + 12 )..] );
				return ((long)xMax - xMin + 1, (long)yMax - yMin + 1);
			}
			if ( size < 0 ) return null;
			i += size;
		}
		return null;
	}

	static (long, long)? Radiance( ReadOnlySpan<byte> f )
	{
		var head = Encoding.ASCII.GetString( f[..Math.Min( f.Length, 4096 )] );
		var m = RadianceSize().Match( head );
		if ( !m.Success ) return null;
		// Digits beyond a long are as absurd as long.MaxValue.
		static long Side( string digits ) => long.TryParse( digits, out var n ) ? n : long.MaxValue;
		return (Side( m.Groups[2].Value ), Side( m.Groups[1].Value ));
	}

	[GeneratedRegex( @"\n[-+]Y (\d+) [-+]X (\d+)" )]
	private static partial Regex RadianceSize();
}

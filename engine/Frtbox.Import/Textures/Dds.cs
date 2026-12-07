using System.Buffers.Binary;

namespace Frtbox.Import.Textures;

// The DDS files the engine saves its bakes as: a DX10 header, uncompressed or block compressed, a 2D texture, a cube or a volume, with the mips it was saved with
public static class Dds
{
	public static bool Is( ReadOnlySpan<byte> file ) => file.Length >= 4 && file[..4].SequenceEqual( "DDS "u8 );

	public static TextureData Read( byte[] file )
	{
		if ( !Is( file ) || file.Length < 148 ) throw new InvalidDataException( "not a DDS file" );
		int Int( int at ) => BinaryPrimitives.ReadInt32LittleEndian( file.AsSpan( at ) );

		if ( Int( 4 ) != 124 || Int( 76 ) != 32 || !file.AsSpan( 84, 4 ).SequenceEqual( "DX10"u8 ) ) throw new InvalidDataException( "a DDS without a DX10 header" );

		var (format, kind) = Int( 128 ) switch
		{
			10 => (TextureFormat.Rgba16Float, TextureKind.Hdr),
			2 => (TextureFormat.Rgba32Float, TextureKind.Hdr),
			28 => (TextureFormat.Rgba8, TextureKind.Linear),
			29 => (TextureFormat.Rgba8, TextureKind.Color),
			95 => (TextureFormat.Bc6h, TextureKind.Hdr),
			98 => (TextureFormat.Bc7, TextureKind.Linear),
			99 => (TextureFormat.Bc7, TextureKind.Color),
			var other => throw new InvalidDataException( $"DXGI format {other} isn't read" ),
		};

		int width = Int( 16 ), height = Int( 12 ), mips = Math.Max( 1, Int( 28 ) );
		bool cube = (Int( 136 ) & 0x4) != 0;
		int depth = Int( 132 ) == 4 ? Math.Max( 1, Int( 24 ) ) : 1;
		if ( width < 1 || height < 1 || width > 16384 || height > 16384 || depth > 2048 || Int( 140 ) > 1 ) throw new InvalidDataException( $"a {width}x{height}x{depth} DDS with {Int( 140 )} array slices isn't read" );
		if ( cube && (width != height || depth > 1) ) throw new InvalidDataException( $"a {width}x{height}x{depth} DDS cube isn't read" );
		if ( mips > TextureData.MipLevels( Math.Max( width, height ), depth ) ) throw new InvalidDataException( $"a {width}x{height}x{depth} DDS with {mips} mips isn't read" );

		// Counted wide, and the data has to be in the file: that bounds what's made from it
		var faces = cube ? 6 : 1;
		long layer = 0;
		for ( int m = 0; m < mips; m++ ) layer += MipBytes( width, height, depth, m, format );
		if ( layer * faces > MostBytes ) throw new InvalidDataException( $"a {width}x{height}x{depth} DDS of {layer * faces} bytes isn't read" );
		if ( 148 + layer * faces > file.Length ) throw new InvalidDataException( $"the DDS ends {148 + layer * faces - file.Length} bytes short" );

		var data = new TextureData { Width = width, Height = height, Depth = depth, Levels = mips, Format = format, HasMipmaps = mips > 1, IsCube = cube, Kind = kind };
		for ( int face = 0, at = 148; face < faces; face++, at += (int)layer ) data.Layers.Add( file[at..(at + (int)layer)] );

		return data;
	}

	const long MostBytes = 1L << 30;

	static long MipBytes( int width, int height, int depth, int mip, TextureFormat format )
	{
		long w = Math.Max( width >> mip, 1 ), h = Math.Max( height >> mip, 1 ), d = Math.Max( depth >> mip, 1 );
		var texels = format switch
		{
			TextureFormat.Rgba8 => w * h * 4,
			TextureFormat.Rgba16Float => w * h * 8,
			TextureFormat.Rgba32Float => w * h * 16,
			_ => ((w + 3) / 4) * ((h + 3) / 4) * 16,
		};
		return texels * d;
	}
}

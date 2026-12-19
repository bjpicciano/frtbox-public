using Borealis.Content;
using Borealis.Vulkan;

namespace Borealis.Source2.Materials;

#pragma warning disable CS1591

public sealed partial class TextureFile
{
	/// <summary>Its sprite sheet, or null: the sequences its source file gives it.</summary>
	public TextureSheet Sheet { get; private init; }

	// The first topMip entries may be null when only coarser mips are given (streaming).
	public static TextureFile FromMips( int width, int height, Format format, byte[][] mips, TextureDimension dimension = TextureDimension.Texture2D, int depth = 1, int slices = 1, int topMip = 0, string source = null, TextureSheet sheet = null )
	{
		ArgumentNullException.ThrowIfNull( mips );
		if ( width < 1 || height < 1 || mips.Length < 1 ) throw new ArgumentException( "A texture needs a size and at least one mip" );
		if ( format == Format.Unknown ) throw new ArgumentException( "A texture needs a Borealis.Vulkan format", nameof( format ) );
		var texture = new TextureFile
		{
			Width = width,
			Height = height,
			Depth = depth,
			Slices = slices,
			Mips = mips.Length,
			Format = format,
			Dimension = dimension,
			MipData = mips,
			TopMip = topMip,
			Source = source,
			Sheet = sheet,
			TailTop = TailTopOf( width, height, depth, slices, format, dimension, mips.Length ),
		};

		texture.mipHashes = new long[mips.Length];
		for ( int mip = topMip; mip < mips.Length; mip++ )
		{
			if ( mips[mip] is null || mips[mip].Length < texture.MipBytes( mip ) ) throw new ArgumentException( $"Mip {mip} holds {mips[mip]?.Length ?? 0} bytes, needs {texture.MipBytes( mip )}" );
			texture.mipHashes[mip] = Hash( texture.Mip( mip ) );
		}

		return texture;
	}

	/// <summary>
	/// Mips <paramref name="top"/> to <paramref name="end"/> of a runtime source, packed in <paramref name="data"/> as upstream's
	/// reader lays out a compiled texture's mips: smallest first, from <paramref name="rental"/>'s offset when it's a rented
	/// piece, which is returned once its mips are copied out.
	/// </summary>
	internal static TextureFile FromMips( int width, int height, int mips, Format format, int tail, int top, int end, byte[] data, ContentBuffer rental = default )
	{
		var texture = new TextureFile
		{
			Width = width,
			Height = height,
			Depth = 1,
			Slices = 1,
			Mips = mips,
			Dimension = TextureDimension.Texture2D,
			Format = format,
			TopMip = top,
			TailTop = tail,
			MipData = new byte[mips][],
		};

		var offset = rental.IsNull ? 0 : rental.Offset;
		for ( int mip = end - 1; mip >= top; mip-- )
		{
			var size = texture.MipBytes( mip );
			texture.MipData[mip] = data.AsSpan( offset, size ).ToArray();
			offset = checked(offset + size);
		}

		if ( offset - (rental.IsNull ? 0 : rental.Offset) != (rental.IsNull ? data.Length : rental.Length) ) throw new System.IO.InvalidDataException( "Unexpected mip data size." );
		if ( !rental.IsNull ) ContentBuffers.Return( rental );
		return texture;
	}

	static int TailTopOf( int width, int height, int depth, int slices, Format format, TextureDimension dimension, int mips )
	{
		long bytes = 0;
		for ( int mip = mips - 1; mip >= 0; mip-- )
		{
			var w = Math.Max( width >> mip, 1 );
			var h = Math.Max( height >> mip, 1 );
			var d = dimension == TextureDimension.Texture3D ? Math.Max( depth >> mip, 1 ) : 1;
			bytes += (long)format.RowPitch( w ) * format.Rows( h ) * d * slices;
			if ( bytes > TailBytes && mip < mips - 1 ) return mip + 1;
		}

		return 0;
	}
}

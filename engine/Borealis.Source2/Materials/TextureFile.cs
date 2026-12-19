using Borealis.Vulkan;
using Borealis.Source2.Compression;
using System.Buffers.Binary;
using System.IO;

namespace Borealis.Source2.Materials;

/// <summary>
/// A compiled texture (<c>.vtex_c</c>) with a <c>VTEX_Header_t</c> header and mip data in smallest-first order.
/// Each mip stores its slices together and can be raw, LZ4 or Zstandard. PNG textures are one mip.
/// </summary>
public sealed partial class TextureFile
{
	// f&rtbox: partial for FromMips (TextureFile.FromMips.cs), which makes one from pixels. Without the reader of a compiled
	// .vtex_c (Read, ReadPooled, PrefixNeeded, the header) and the file it kept to decode mips from later, so no mip is
	// pooled or left undecoded.
	/// <summary>Size of mip 0.</summary>
	public int Width { get; private init; }

	/// <summary>Size of mip 0.</summary>
	public int Height { get; private init; }

	/// <summary>Depth of a volume; 1 otherwise.</summary>
	public int Depth { get; private init; }

	/// <summary>Slices per mip: 6 per cube, the layer count of an array.</summary>
	public int Slices { get; private init; }

	/// <summary>Mip levels.</summary>
	public int Mips { get; private init; }

	/// <summary><c>VTEX_Format_t</c>.</summary>
	public int SourceFormat { get; private init; }

	/// <summary>The Borealis.Vulkan format, or <see cref="Format.Unknown"/> for ones it has no form of (JPEG, ETC).</summary>
	public Format Format { get; private init; }

	/// <summary>Its shape.</summary>
	public TextureDimension Dimension { get; private init; }

	/// <summary>
	/// Each mip's data (all its slices, tightly packed), largest first; null for the mips finer than <see cref="TopMip"/>
	/// when only some were read. Read pooled, each array may be longer than its mip and a mip stored raw is a slice of the
	/// file's array or of the piece its raw mips were moved to (<see cref="Mip"/> is exactly it), and they're gone once
	/// <see cref="Release"/>d.
	/// </summary>
	public byte[][] MipData { get; private init; }

	/// <summary>Whether its mips are in <see cref="ContentBuffers"/> arrays, until <see cref="Release"/>.</summary>
	public bool Pooled { get; private set; }

	/// <summary>Bytes of the arrays its mips are held in, until <see cref="Release"/> for a pooled read.</summary>
	public long HeldBytes
	{
		get
		{
			long whole = 0;
			foreach ( var mip in MipData ) whole += mip?.Length ?? 0;
			return whole;
		}
	}

	/// <summary>Return all slices of a mip, decoding it on first access if needed.</summary>
	public ReadOnlySpan<byte> Mip( int mip )
	{
		return MipData[mip].AsSpan( 0, MipBytes( mip ) );
	}

	/// <summary>
	/// Return pooled buffers after upload. Call once for a pooled texture, after its final CPU read.
	/// </summary>
	public void Release()
	{
		if ( !Pooled ) return;
		Pooled = false;
		for ( int mip = 0; mip < MipData.Length; mip++ )
		{
			MipData[mip] = null;
		}
	}

	/// <summary>
	/// Decode every mip <see cref="ReadPooled"/> left to be decoded, into <see cref="ContentBuffers"/> pieces, and let the
	/// file go, its raw mips moved to a piece of their own when they're a small part of it (<see cref="Compact"/>).
	/// </summary>
	public void Decode()
	{
	}

	/// <summary>Index of the finest loaded mip, or zero for an unsupported format.</summary>
	public int TopMip { get; private init; }

	/// <summary>The file on disk it was read from, when its reader says (null for a package's): its finer mips are read from there.</summary>
	public string Source { get; set; }

	/// <summary>
	/// The finest mip of its tail: the smallest mips that fit <see cref="TailBytes"/> together, at least the last. Texture
	/// streaming keeps them always.
	/// </summary>
	public int TailTop { get; private init; }

	/// <summary>Bytes of mips a tail fits in.</summary>
	public const int TailBytes = 64 << 10;

	/// <summary>Read from <see cref="TailTop"/>, as <see cref="Read(byte[], int)"/>'s top.</summary>
	public const int Tail = -1;

	/// <summary>A mip's decoded bytes, every slice.</summary>
	public int MipBytes( int mip )
	{
		var w = Math.Max( Width >> mip, 1 );
		var h = Math.Max( Height >> mip, 1 );
		var d = Dimension == TextureDimension.Texture3D ? Math.Max( Depth >> mip, 1 ) : 1;
		return Format.RowPitch( w ) * Format.Rows( h ) * d * Slices;
	}

	/// <summary>Bytes decompressed into mip storage. This excludes mips decoded into staging scratch space.</summary>
	public long DecodedBytes { get; private set; }

	// Each read mip's stored bytes, hashed as they're read (0 for a PNG's, which are made from it); null when not hashed
	long[] mipHashes;

	static long Hash( ReadOnlySpan<byte> bytes )
	{
		var hash = new HashCode();
		hash.AddBytes( bytes );
		return (long)(uint)hash.ToHashCode() << 32 | (uint)bytes.Length;
	}

	/// <summary>
	/// Process-local hash of the stored bytes from <paramref name="from"/> through the coarsest mip. Returns zero if any
	/// requested mip is missing or unhashed. Only <see cref="ReadPooledUndecodedFrom"/> hashes mips, and it skips PNGs.
	/// </summary>
	public long ContentHash( int from )
	{
		if ( mipHashes is null || from < TopMip || from >= Mips ) return 0;
		var hash = new HashCode();
		for ( int mip = from; mip < Mips; mip++ )
		{
			if ( mipHashes[mip] == 0 ) return 0;
			hash.Add( mipHashes[mip] );
		}

		return (long)(uint)hash.ToHashCode() << 32 | (uint)(Mips - from) | 1L << 31;
	}

	/// <summary>
	/// Create a sampled texture from all loaded mips and slices, with both linear and sRGB views where supported.
	/// Unsupported formats throw. A failed upload releases the texture before propagating the exception.
	/// </summary>
	public TextureHandle Create( Device gpu, string name )
	{
		var texture = CreateEmpty( gpu, name );
		try
		{
			for ( int mip = TopMip; mip < Mips; mip++ ) Write( gpu, texture, mip );
		}
		catch
		{
			gpu.Destroy( texture );
			throw;
		}

		return texture;
	}

	/// <summary>
	/// A sampled texture of the mips read (<see cref="TopMip"/> its first), nothing written yet: fill each with
	/// <see cref="Write"/>.
	/// </summary>
	public TextureHandle CreateEmpty( Device gpu, string name )
	{
		if ( Format == Format.Unknown ) throw new NotSupportedException( $"{name}: VTEX format {SourceFormat} has no Borealis.Vulkan form" );

		return gpu.CreateTexture( new TextureInfo
		{
			Width = Math.Max( Width >> TopMip, 1 ),
			Height = Math.Max( Height >> TopMip, 1 ),
			Depth = Dimension == TextureDimension.Texture3D ? Math.Max( Depth >> TopMip, 1 ) : Depth,
			Layers = Dimension is TextureDimension.TextureCube or TextureDimension.TextureCubeArray ? Slices / 6 : Slices,
			Mips = Mips - TopMip,
			Samples = 1,
			Dimension = Dimension,
			Format = Format,
			Usage = TextureUsage.Sampled | TextureUsage.CopyDestination | TextureUsage.CopySource,
			Name = name,
			Content = true,
		} );
	}

	/// <summary>Block rows of a mip: what <see cref="WriteRows"/> writes a band of.</summary>
	public int MipRows( int mip ) => Format.Rows( Math.Max( Height >> mip, 1 ) );

	/// <summary>
	/// Write a band of one read mip into <see cref="CreateEmpty"/>'s texture: block rows from <paramref name="firstRow"/>, as
	/// many whole rows as fit <paramref name="maxBytes"/> (at least one with <paramref name="atLeastOne"/>), so a mip larger
	/// than a frame's uploads goes over several. A volume or a texture of several slices goes whole, if it fits or
	/// <paramref name="atLeastOne"/>. The rows written; their bytes in <paramref name="bytes"/>.
	/// </summary>
	public int WriteRows( Device gpu, TextureHandle texture, int mip, int firstRow, long maxBytes, bool atLeastOne, out long bytes )
	{
		bytes = 0;
		var rows = MipRows( mip );
		var data = Mip( mip );
		if ( Slices > 1 || Dimension == TextureDimension.Texture3D )
		{
			if ( data.Length > maxBytes && !atLeastOne ) return 0;
			bytes = Write( gpu, texture, mip );
			return rows;
		}

		var pitch = Format.RowPitch( Math.Max( Width >> mip, 1 ) );
		var count = (int)Math.Min( rows - firstRow, Math.Max( maxBytes, 0 ) / pitch );
		if ( count <= 0 && atLeastOne ) count = 1;
		if ( count <= 0 ) return 0;

		var blockHeight = Format.IsCompressed() ? 4 : 1;
		var height = Math.Max( Height >> mip, 1 );
		var y = firstRow * blockHeight;
		gpu.WriteTextureRows( texture, data.Slice( firstRow * pitch, count * pitch ), mip - TopMip, 0, y, Math.Min( count * blockHeight, height - y ), firstRow == 0 ? ImageLayout.Undefined : ImageLayout.ShaderRead );
		bytes = (long)count * pitch;
		return count;
	}

	/// <summary>Write one read mip, every slice, into <see cref="CreateEmpty"/>'s texture; its bytes.</summary>
	public int Write( Device gpu, TextureHandle texture, int mip )
	{
		var data = Mip( mip );
		var size = data.Length / Slices;
		for ( int slice = 0; slice < Slices; slice++ ) gpu.WriteTexture( texture, data.Slice( slice * size, size ), mip - TopMip, slice );
		return data.Length;
	}

	/// <summary>
	/// As <see cref="Create(Device, string)"/>, with every mip and slice written by <paramref name="list"/> instead of a
	/// submission that waits: readable (<see cref="ImageLayout.ShaderRead"/>) once the list has run.
	/// </summary>
	public TextureHandle Create( Device gpu, string name, CommandList list )
	{
		var texture = CreateEmpty( gpu, name );
		list.Barrier( TextureBarrier.Transition( texture, ImageLayout.Undefined, ImageLayout.CopyDestination, PipelineStage.AllCommands, MemoryAccess.None, PipelineStage.Transfer, MemoryAccess.TransferWrite ) );
		for ( int mip = TopMip; mip < Mips; mip++ )
		{
			var data = Mip( mip );
			var size = data.Length / Slices;
			int width = Math.Max( Width >> mip, 1 ), height = Math.Max( Height >> mip, 1 );
			for ( int slice = 0; slice < Slices; slice++ ) list.UpdateTexture( texture, data.Slice( slice * size, size ), mip - TopMip, slice, width, height );
		}

		list.Barrier( TextureBarrier.Transition( texture, ImageLayout.CopyDestination, ImageLayout.ShaderRead, PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.AllCommands, MemoryAccess.ShaderRead ) );
		return texture;
	}

	/// <summary>Bytes <see cref="Stage"/> writes: every mip read, each slice from a 16-byte boundary that's a whole texel block too.</summary>
	public long StagedBytes
	{
		get
		{
			long at = 0;
			var alignment = StageAlignment;
			for ( int mip = TopMip; mip < Mips; mip++ )
			{
				var size = MipBytes( mip ) / Slices;
				for ( int slice = 0; slice < Slices; slice++ ) at = Staged( at, alignment ) + size;
			}

			return at;
		}
	}

	/// <summary>
	/// Where each staged slice starts a multiple of: 16 bytes and the format's block (a copy's buffer offset is a whole
	/// block), 48 for 12-byte <see cref="Format.RGB32Float"/> texels.
	/// </summary>
	int StageAlignment
	{
		get
		{
			var block = Format.BytesPerBlock();
			return block <= 0 ? 16 : 16 * (block >> Math.Min( 4, System.Numerics.BitOperations.TrailingZeroCount( block ) ));
		}
	}

	static long Staged( long at, int alignment ) => (at + alignment - 1) / alignment * alignment;

	/// <summary>
	/// Stage all loaded mips and slices in at least <see cref="StagedBytes"/> bytes for <see cref="CopyStaged"/>.
	/// For contiguous deferred mips, the mapped staging path decodes into a rented scratch buffer and copies from there.
	/// </summary>
	public void Stage( Device gpu, BufferHandle staging )
	{
		long at = 0;
		var alignment = StageAlignment;
		for ( int mip = TopMip; mip < Mips; mip++ )
		{
			var data = Mip( mip );
			var size = data.Length / Slices;
			for ( int slice = 0; slice < Slices; slice++ )
			{
				at = Staged( at, alignment );
				gpu.WriteBuffer( staging, data.Slice( slice * size, size ), at );
				at += size;
			}
		}
	}

	/// <summary>
	/// Record copies of what <see cref="Stage"/> wrote into every mip and slice of <paramref name="texture"/>, as
	/// <see cref="Create(Device, string, CommandList)"/> writes them: readable (<see cref="ImageLayout.ShaderRead"/>) once the
	/// list has run.
	/// </summary>
	public void CopyStaged( CommandList list, BufferHandle staging, TextureHandle texture )
	{
		list.Barrier( TextureBarrier.Transition( texture, ImageLayout.Undefined, ImageLayout.CopyDestination, PipelineStage.AllCommands, MemoryAccess.None, PipelineStage.Transfer, MemoryAccess.TransferWrite ) );
		long at = 0;
		var alignment = StageAlignment;
		for ( int mip = TopMip; mip < Mips; mip++ )
		{
			var size = MipBytes( mip ) / Slices;
			int width = Math.Max( Width >> mip, 1 ), height = Math.Max( Height >> mip, 1 );
			for ( int slice = 0; slice < Slices; slice++ )
			{
				at = Staged( at, alignment );
				list.CopyBufferToTexture( staging, at, texture, mip - TopMip, slice, width, height );
				at += size;
			}
		}

		list.Barrier( TextureBarrier.Transition( texture, ImageLayout.CopyDestination, ImageLayout.ShaderRead, PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.AllCommands, MemoryAccess.ShaderRead ) );
	}
}

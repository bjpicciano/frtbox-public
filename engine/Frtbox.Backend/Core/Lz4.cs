using System;
using System.Buffers;
using System.Buffers.Binary;
using Frtbox.Backend.Bindings;
using K4os.Compression.LZ4;
using K4os.Compression.LZ4.Streams;
using K4os.Hash.xxHash;

namespace Frtbox.Backend.Core;

// Errors return a negative size, as the C library does.
internal sealed unsafe class Lz4 : ILZ4GlueStatic
{
	static LZ4Level Level( int level ) => (LZ4Level)Math.Clamp( level, 0, 12 );

	int ILZ4GlueStatic.CompressBound( int inputSize ) => inputSize < 0 ? 0 : LZ4Codec.MaximumOutputSize( inputSize );

	int ILZ4GlueStatic.Compress( IntPtr src, IntPtr dst, int srcSize, int dstCapacity )
	{
		return LZ4Codec.Encode( (byte*)src, srcSize, (byte*)dst, dstCapacity, LZ4Level.L00_FAST );
	}

	int ILZ4GlueStatic.CompressHC( IntPtr src, IntPtr dst, int srcSize, int dstCapacity, int compressionLevel )
	{
		return LZ4Codec.Encode( (byte*)src, srcSize, (byte*)dst, dstCapacity, Level( compressionLevel ) );
	}

	int ILZ4GlueStatic.Decompress( IntPtr src, IntPtr dst, int compressedSize, int dstCapacity )
	{
		return LZ4Codec.Decode( (byte*)src, compressedSize, (byte*)dst, dstCapacity );
	}

	int ILZ4GlueStatic.CompressFrameBound( int inputSize )
	{
		if ( inputSize < 0 ) return 0;
		return inputSize + (inputSize / (64 * 1024) + 1) * 4 + 15 + 4;
	}

	// Content size in the header: DecompressFrame sizes its output from it, and the K4os frame writer can't record one.
	int ILZ4GlueStatic.CompressFrame( IntPtr src, IntPtr dst, int srcSize, int dstCapacity, int compressionLevel )
	{
		const int Block = 64 * 1024;
		if ( srcSize < 0 || dstCapacity < 19 ) return -1;
		var source = new ReadOnlySpan<byte>( (void*)src, srcSize );
		var d = new Span<byte>( (void*)dst, dstCapacity );

		BinaryPrimitives.WriteUInt32LittleEndian( d, 0x184D2204 );
		d[4] = 0x40 | 0x20 | 0x08; // version 1, independent blocks, content size
		d[5] = 0x40; // 64KB maximum block size
		BinaryPrimitives.WriteUInt64LittleEndian( d[6..], (ulong)srcSize );
		d[14] = (byte)((XXH32.DigestOf( d.Slice( 4, 10 ) ) >> 8) & 0xFF);
		int pos = 15;

		for ( int offset = 0; offset < srcSize; offset += Block )
		{
			var chunk = source.Slice( offset, Math.Min( Block, srcSize - offset ) );
			if ( pos + 4 + chunk.Length > d.Length ) return -1;

			int compressed = LZ4Codec.Encode( chunk, d[(pos + 4)..], Level( compressionLevel ) );
			if ( compressed <= 0 || compressed >= chunk.Length )
			{
				chunk.CopyTo( d[(pos + 4)..] );
				BinaryPrimitives.WriteUInt32LittleEndian( d[pos..], (uint)chunk.Length | 0x80000000u );
				pos += 4 + chunk.Length;
			}
			else
			{
				BinaryPrimitives.WriteUInt32LittleEndian( d[pos..], (uint)compressed );
				pos += 4 + compressed;
			}
		}

		if ( pos + 4 > d.Length ) return -1;
		BinaryPrimitives.WriteUInt32LittleEndian( d[pos..], 0 );
		return pos + 4;
	}

	long ILZ4GlueStatic.GetFrameContentSize( IntPtr src, int srcSize )
	{
		if ( srcSize < 7 ) return -1;
		var data = new ReadOnlySpan<byte>( (void*)src, srcSize );
		if ( BinaryPrimitives.ReadUInt32LittleEndian( data ) != 0x184D2204 ) return -1;

		byte flags = data[4];
		if ( (flags & 0x08) == 0 ) return 0;
		if ( data.Length < 14 ) return -1;

		return (long)BinaryPrimitives.ReadUInt64LittleEndian( data[6..] );
	}

	int ILZ4GlueStatic.DecompressFrame( IntPtr src, IntPtr dst, int srcSize, int dstCapacity )
	{
		try
		{
			var output = new ArrayBufferWriter<byte>( Math.Max( dstCapacity, 1 ) );
			LZ4Frame.Decode( new ReadOnlySpan<byte>( (void*)src, srcSize ), output );
			if ( output.WrittenCount > dstCapacity ) return -1;

			output.WrittenSpan.CopyTo( new Span<byte>( (void*)dst, dstCapacity ) );
			return output.WrittenCount;
		}
		catch ( Exception )
		{
			return -1;
		}
	}
}

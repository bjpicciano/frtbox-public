using System;
using System.Buffers.Binary;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

// MurmurHash64A (public domain); only our own reader looks up its values, so no other engine's need matching.
internal sealed unsafe class MurmurHash : INativeLowLevelStatic
{
	ulong INativeLowLevelStatic.MurmurHash64( IntPtr key, int len, uint seed )
	{
		if ( len <= 0 || key == IntPtr.Zero ) return Hash64A( [], seed );
		return Hash64A( new ReadOnlySpan<byte>( (void*)key, len ), seed );
	}

	public static ulong Hash64A( ReadOnlySpan<byte> data, uint seed )
	{
		const ulong m = 0xc6a4a7935bd1e995UL;
		const int r = 47;

		var h = seed ^ ((ulong)data.Length * m);

		var blocks = data.Length / 8;
		for ( var i = 0; i < blocks; i++ )
		{
			var k = BinaryPrimitives.ReadUInt64LittleEndian( data.Slice( i * 8, 8 ) );
			k *= m;
			k ^= k >> r;
			k *= m;
			h ^= k;
			h *= m;
		}

		var tail = data[(blocks * 8)..];
		if ( tail.Length > 0 )
		{
			for ( var i = tail.Length - 1; i >= 0; i-- ) h ^= (ulong)tail[i] << (8 * i);
			h *= m;
		}

		h ^= h >> r;
		h *= m;
		h ^= h >> r;
		return h;
	}
}

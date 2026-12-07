using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Frtbox.Audio.Decoding;

// Reading past the end is the end-of-packet condition, not an error (Vorbis I §2.1.8): the bits read there are zero.
internal ref struct VorbisBits
{
	readonly ReadOnlySpan<byte> _data;
	readonly long _totalBits;
	ulong _acc;
	int _accBits;  // 64 once the data is used up: the rest reads as zero
	int _next;
	long _consumed;

	public VorbisBits( ReadOnlySpan<byte> data )
	{
		_data = data;
		_totalBits = (long)data.Length * 8;
	}

	public readonly bool EndOfPacket => _consumed > _totalBits;

	public readonly long RemainingBits => Math.Max( 0, _totalBits - _consumed );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	void Refill()
	{
		if ( _accBits > 32 ) return;
		if ( _next + 4 <= _data.Length )
		{
			_acc |= (ulong)BinaryPrimitives.ReadUInt32LittleEndian( _data[_next..] ) << _accBits;
			_next += 4;
			_accBits += 32;
			return;
		}
		while ( _accBits <= 56 )
		{
			if ( _next >= _data.Length ) { _accBits = 64; return; } // bits above _accBits in _acc are already zero
			_acc |= (ulong)_data[_next++] << _accBits;
			_accBits += 8;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public uint Read( int count )
	{
		if ( count == 0 ) return 0;
		Refill();
		var value = (uint)(_acc & (count == 32 ? 0xFFFFFFFFUL : (1UL << count) - 1));
		Consume( count );
		return value;
	}

	public bool ReadBit() => Read( 1 ) != 0;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public uint Peek32()
	{
		Refill();
		return (uint)_acc;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public void Consume( int count )
	{
		_acc >>= count;
		_accBits -= count;
		_consumed += count;
	}

	public void Skip( long count )
	{
		while ( count > 32 && !EndOfPacket ) { Read( 32 ); count -= 32; }
		if ( count > 0 ) Read( (int)count );
	}
}

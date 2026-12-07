using System.Numerics;
using System.Runtime.CompilerServices;

namespace Frtbox.Audio.Decoding;

// Immutable after setup and shared by every decoder of the stream.
internal sealed class VorbisCodebook
{
	public const int MaxCodewordLength = 32;
	const int FastBits = 10;

	public readonly int Dimensions;
	public readonly int Entries;
	public readonly int UsedEntries;

	public readonly float[]? Values;

	// Codewords of at most FastBits bits, by the next FastBits bits of the stream (first bit read lowest): entry + 1 in
	// the high bits and the codeword length in the low 6, or 0 when the codeword is longer.
	readonly int[] _fast;
	readonly int _fastBits;

	// Every codeword longer than _fastBits as an MSB-first bit string left-aligned in 32 bits, sorted, with its entry and length.
	readonly uint[] _longCodes;
	readonly int[] _longEntries;
	readonly byte[] _longLengths;

	VorbisCodebook( int dimensions, int entries, int used, float[]? values, int[] fast, int fastBits, uint[] longCodes, int[] longEntries, byte[] longLengths )
	{
		Dimensions = dimensions;
		Entries = entries;
		UsedEntries = used;
		Values = values;
		_fast = fast;
		_fastBits = fastBits;
		_longCodes = longCodes;
		_longEntries = longEntries;
		_longLengths = longLengths;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public int DecodeScalar( ref VorbisBits bits )
	{
		var peek = bits.Peek32();
		var hit = _fast[peek & ((1u << _fastBits) - 1)];
		if ( hit != 0 )
		{
			bits.Consume( hit & 63 );
			return bits.EndOfPacket ? -1 : (hit >> 6) - 1;
		}
		return DecodeLong( ref bits, peek );
	}

	int DecodeLong( ref VorbisBits bits, uint peek )
	{
		if ( _longCodes.Length == 0 ) return -1;
		// The stream's next bits as an MSB-first string: the codeword is the largest one not above it.
		var key = ReverseBits( peek );
		int lo = 0, hi = _longCodes.Length - 1;
		if ( key < _longCodes[0] ) return -1; // can't happen in a complete code: every string has a codeword prefix
		while ( lo < hi )
		{
			var mid = (lo + hi + 1) >> 1;
			if ( _longCodes[mid] <= key ) lo = mid;
			else hi = mid - 1;
		}
		bits.Consume( _longLengths[lo] );
		return bits.EndOfPacket ? -1 : _longEntries[lo];
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool DecodeVector( ref VorbisBits bits, out int offset )
	{
		var entry = DecodeScalar( ref bits );
		offset = entry * Dimensions;
		return entry >= 0;
	}

	static uint ReverseBits( uint v )
	{
		v = ((v >> 1) & 0x55555555u) | ((v & 0x55555555u) << 1);
		v = ((v >> 2) & 0x33333333u) | ((v & 0x33333333u) << 2);
		v = ((v >> 4) & 0x0F0F0F0Fu) | ((v & 0x0F0F0F0Fu) << 4);
		v = ((v >> 8) & 0x00FF00FFu) | ((v & 0x00FF00FFu) << 8);
		return (v >> 16) | (v << 16);
	}

	public static VorbisCodebook Read( ref VorbisBits bits, VorbisBudget budget )
	{
		if ( bits.Read( 24 ) != 0x564342 ) throw new AudioFormatException( "Vorbis codebook sync lost" );
		var dimensions = (int)bits.Read( 16 );
		var entries = (int)bits.Read( 24 );
		if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );
		if ( dimensions == 0 || entries == 0 ) throw new AudioFormatException( "Vorbis codebook with no entries or dimensions" );
		if ( entries > VorbisBudget.MaxEntriesPerBook ) throw new AudioFormatException( $"Vorbis codebook of {entries} entries" );
		budget.ChargeEntries( entries );

		var lengths = new byte[entries];
		if ( !bits.ReadBit() )
		{
			var sparse = bits.ReadBit();
			for ( var e = 0; e < entries; e++ )
			{
				if ( sparse && !bits.ReadBit() ) continue;
				lengths[e] = (byte)(bits.Read( 5 ) + 1);
			}
		}
		else
		{
			var current = 0;
			var length = (int)bits.Read( 5 ) + 1;
			while ( current < entries )
			{
				if ( length > MaxCodewordLength ) throw new AudioFormatException( "Vorbis codeword longer than 32 bits" );
				var number = (int)bits.Read( ILog( (uint)(entries - current) ) );
				if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );
				if ( number > entries - current ) throw new AudioFormatException( "Vorbis codebook lengths overrun" );
				lengths.AsSpan( current, number ).Fill( (byte)length );
				current += number;
				length++;
			}
		}

		var lookup = (int)bits.Read( 4 );
		float[]? values = null;
		if ( lookup is 1 or 2 )
		{
			var minimum = Float32Unpack( bits.Read( 32 ) );
			var delta = Float32Unpack( bits.Read( 32 ) );
			var valueBits = (int)bits.Read( 4 ) + 1;
			var sequence = bits.ReadBit();
			var lookupValues = lookup == 1 ? Lookup1Values( entries, dimensions ) : (long)entries * dimensions;
			budget.ChargeValues( (long)entries * dimensions );
			// Each multiplicand is at least one bit, so a count the packet can't hold ends the stream before it allocates.
			if ( lookupValues * valueBits > bits.RemainingBits ) throw new AudioFormatException( "Vorbis setup header truncated" );
			var multiplicands = new uint[lookupValues];
			for ( var i = 0; i < multiplicands.Length; i++ ) multiplicands[i] = bits.Read( valueBits );
			if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );
			values = Unquantize( lookup, entries, dimensions, (int)lookupValues, multiplicands, minimum, delta, sequence );
		}
		else if ( lookup != 0 )
		{
			throw new AudioFormatException( $"Vorbis codebook lookup type {lookup}" );
		}
		if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );

		return Build( dimensions, entries, lengths, values );
	}

	// In single precision, as the reference decoder computes it (§3.2.1).
	static float[] Unquantize( int lookup, int entries, int dimensions, int lookupValues, uint[] multiplicands, float minimum, float delta, bool sequence )
	{
		var values = new float[(long)entries * dimensions];
		for ( var e = 0; e < entries; e++ )
		{
			float last = 0;
			long divisor = 1;
			for ( var d = 0; d < dimensions; d++ )
			{
				var index = lookup == 1 ? (int)(e / divisor % lookupValues) : e * dimensions + d;
				var v = multiplicands[index] * delta + minimum + last;
				values[(long)e * dimensions + d] = v;
				if ( sequence ) last = v;
				// Once the divisor passes the entry count every further index is 0: stop it growing.
				if ( lookup == 1 && divisor <= entries ) divisor *= lookupValues;
			}
		}
		return values;
	}

	// The marker method of libvorbis's codebook construction (§3.2.1). Over- and under-full length lists are rejected, except a
	// single used entry, which the specification's errata allow with length 1.
	static VorbisCodebook Build( int dimensions, int entries, byte[] lengths, float[]? values )
	{
		var used = 0;
		var single = -1;
		for ( var e = 0; e < entries; e++ )
			if ( lengths[e] > 0 ) { used++; single = e; }

		if ( used == 0 ) return new VorbisCodebook( dimensions, entries, 0, values, new int[2], 1, [], [], [] );
		if ( used == 1 )
		{
			if ( lengths[single] != 1 ) throw new AudioFormatException( "Vorbis single-entry codebook with a codeword longer than 1 bit" );
			// Both bit values decode to the one entry.
			var one = ((single + 1) << 6) | 1;
			return new VorbisCodebook( dimensions, entries, 1, values, [one, one], 1, [], [], [] );
		}

		var codes = AssignCodewords( lengths, out var maxLength );
		var fastBits = Math.Min( FastBits, maxLength );
		var fast = new int[1 << fastBits];
		var longCount = 0;
		for ( var e = 0; e < entries; e++ )
		{
			int length = lengths[e];
			if ( length == 0 ) continue;
			if ( length > fastBits ) { longCount++; continue; }
			// The stream gives the codeword's first bit first, so its reversal indexes the table, for every value of the bits after it.
			var reversed = ReverseBits( codes[e] ) >> (32 - length);
			var hit = ((e + 1) << 6) | length;
			for ( var fill = (int)reversed; fill < fast.Length; fill += 1 << length ) fast[fill] = hit;
		}

		var longCodes = new uint[longCount];
		var longEntries = new int[longCount];
		var longLengths = new byte[longCount];
		var n = 0;
		for ( var e = 0; e < entries; e++ )
		{
			int length = lengths[e];
			if ( length <= fastBits ) continue;
			longCodes[n] = codes[e] << (32 - length);
			longEntries[n] = e;
			n++;
		}
		Array.Sort( longCodes, longEntries );
		for ( var i = 0; i < longCount; i++ ) longLengths[i] = lengths[longEntries[i]];
		return new VorbisCodebook( dimensions, entries, used, values, fast, fastBits, longCodes, longEntries, longLengths );
	}

	internal static uint[] AssignCodewords( ReadOnlySpan<byte> lengths, out int maxLength )
	{
		var entries = lengths.Length;
		var codes = new uint[entries];
		Span<ulong> next = stackalloc ulong[MaxCodewordLength + 1];
		maxLength = 0;
		for ( var e = 0; e < entries; e++ )
		{
			int length = lengths[e];
			if ( length == 0 ) continue;
			maxLength = Math.Max( maxLength, length );
			var code = next[length];
			if ( code >> length != 0 ) throw new AudioFormatException( "Vorbis codebook lengths over-fill the code" );
			codes[e] = (uint)code;

			// Ancestors: at each length the marker moves to the next free codeword. A left child just taken leaves its
			// sibling; a right child leaves the first child of the next free codeword one level up.
			for ( var k = length; k > 0; k-- )
			{
				if ( (next[k] & 1) == 0 ) { next[k]++; continue; }
				next[k] = k == 1 ? next[1] + 1 : next[k - 1] << 1;
				break;
			}
			// Descendants: longer markers that hung below the codeword just taken hang below its replacement instead.
			for ( var k = length + 1; k <= MaxCodewordLength; k++ )
			{
				if ( next[k] >> 1 != code ) break;
				code = next[k];
				next[k] = next[k - 1] << 1;
			}
		}
		for ( var k = 1; k <= MaxCodewordLength; k++ )
			if ( next[k] != 1UL << k ) throw new AudioFormatException( "Vorbis codebook lengths leave the code under-full" );
		return codes;
	}

	// float32_unpack (§9.2.2), with the exponent held to what a float can carry.
	internal static float Float32Unpack( uint x )
	{
		double mantissa = x & 0x1FFFFF;
		if ( (x & 0x80000000) != 0 ) mantissa = -mantissa;
		var exponent = (int)((x & 0x7FE00000) >> 21) - 788;
		return (float)Math.ScaleB( mantissa, Math.Clamp( exponent, -63, 63 ) );
	}

	// lookup1_values (§9.2.3), in integer arithmetic.
	internal static long Lookup1Values( int entries, int dimensions )
	{
		long lo = 1, hi = entries;
		while ( lo < hi )
		{
			var mid = (lo + hi + 1) / 2;
			if ( PowAtMost( mid, dimensions, entries ) ) lo = mid;
			else hi = mid - 1;
		}
		return lo;
	}

	static bool PowAtMost( long r, int exponent, long limit )
	{
		long acc = 1;
		for ( var i = 0; i < exponent; i++ )
		{
			acc *= r;
			if ( acc > limit ) return false;
		}
		return true;
	}

	public static int ILog( uint v ) => 32 - BitOperations.LeadingZeroCount( v );
}

// Real encoders stay far inside these limits: libvorbis's largest setups (any quality, up to 8 channels) have about 14,000
// entries, 6,561 in one book and 61,000 vector values. A hostile setup header can declare millions.
internal sealed class VorbisBudget
{
	public const int MaxEntriesPerBook = 1 << 16;
	public const long MaxEntries = 1 << 18;
	public const long MaxValues = 1 << 20;
	public const int MaxBooks = 1024;

	long _entries, _values;
	int _books;

	public void ChargeEntries( int entries )
	{
		if ( ++_books > MaxBooks ) throw new AudioFormatException( "Vorbis file declares too many codebooks" );
		_entries += entries;
		if ( _entries > MaxEntries ) throw new AudioFormatException( "Vorbis codebooks too large" );
	}

	public void ChargeValues( long values )
	{
		_values += values;
		if ( _values > MaxValues ) throw new AudioFormatException( "Vorbis codebook vectors too large" );
	}
}

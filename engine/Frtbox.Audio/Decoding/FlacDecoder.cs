using System.Buffers.Binary;

namespace Frtbox.Audio.Decoding;

public sealed class FlacFile : PreparedAudio
{
	internal readonly ReadOnlyMemory<byte> Data;
	internal readonly int FirstFrame;
	internal readonly (long Sample, long Offset)[] SeekPoints;

	internal readonly int NominalBlock;

	public override int SampleRate { get; }
	public override int Channels { get; }
	public override long FrameCount { get; }
	public override SourceEncoding Encoding => SourceEncoding.Flac;
	public override int SourceBitsPerSample { get; }

	public FlacFile( ReadOnlyMemory<byte> file )
	{
		Data = file;
		var data = file.Span;
		var marker = FlacDecoder.FindMarker( data );
		if ( marker < 0 ) throw new AudioFormatException( "Not a FLAC file" );

		var pos = marker + 4;
		var sawInfo = false;
		var last = false;
		long declared = 0;
		int minBlock = 0, maxBlock = 0, maxFrame = 0;
		var seek = new List<(long, long)>();
		while ( !last )
		{
			if ( pos + 4 > data.Length ) throw new AudioFormatException( "FLAC metadata truncated" );
			last = (data[pos] & 0x80) != 0;
			var type = data[pos] & 0x7F;
			var length = data[pos + 1] << 16 | data[pos + 2] << 8 | data[pos + 3];
			var body = data.Slice( pos + 4, Math.Min( length, data.Length - pos - 4 ) );
			if ( type == 0 )
			{
				if ( body.Length < 18 ) throw new AudioFormatException( "FLAC STREAMINFO too short" );
				minBlock = BinaryPrimitives.ReadUInt16BigEndian( body );
				maxBlock = BinaryPrimitives.ReadUInt16BigEndian( body[2..] );
				maxFrame = body[7] << 16 | body[8] << 8 | body[9];
				SampleRate = body[10] << 12 | body[11] << 4 | body[12] >> 4;
				Channels = ((body[12] >> 1) & 7) + 1;
				SourceBitsPerSample = ((body[12] & 1) << 4 | body[13] >> 4) + 1;
				declared = (long)(body[13] & 0xF) << 32 | BinaryPrimitives.ReadUInt32BigEndian( body[14..] );
				sawInfo = true;
			}
			else if ( type == 3 )
			{
				for ( var i = 0; i + 18 <= body.Length; i += 18 )
				{
					var sample = BinaryPrimitives.ReadInt64BigEndian( body[i..] );
					var offset = BinaryPrimitives.ReadInt64BigEndian( body[(i + 8)..] );
					if ( sample == -1 ) continue; // placeholder point
					seek.Add( (sample, offset) );
				}
			}
			pos += 4 + length;
		}

		if ( !sawInfo ) throw new AudioFormatException( "FLAC has no STREAMINFO" );
		if ( SampleRate <= 0 ) throw new AudioFormatException( "FLAC declares no sample rate" );
		FirstFrame = pos;

		// Seek points must lie inside the file, on a frame start, and move forward together; anything else is ignored.
		var valid = new List<(long, long)>();
		long lastSample = -1, lastOffset = -1;
		foreach ( var (sample, offset) in seek )
		{
			if ( sample < 0 || offset < 0 || offset >= data.Length - (long)FirstFrame - 1 || sample <= lastSample || offset < lastOffset ) continue;
			var at = (int)(FirstFrame + offset);
			if ( data[at] != 0xFF || (data[at + 1] & 0xFE) != 0xF8 ) continue;
			// A point whose frame decodes elsewhere is caught by the decoder, which then reads forward from the start.
			valid.Add( (sample, offset) );
			lastSample = sample;
			lastOffset = offset;
		}
		SeekPoints = valid.ToArray();

		if ( SampleRate is < 1000 or > 384000 ) throw new AudioFormatException( $"FLAC sample rate {SampleRate} Hz is out of range" );

		// Fixed-blocking frames are numbered in blocks of the stream's block size: every frame's but the last, so the
		// first frame's says what it is even when STREAMINFO's minimum and maximum differ.
		NominalBlock = minBlock == maxBlock && minBlock >= 16 ? minBlock
			: FlacDecoder.TryReadHeader( data, FirstFrame, SourceBitsPerSample, out var firstHeader ) && !firstHeader.Variable ? firstHeader.BlockSize : 0;
		FrameCount = MeasureLength( data, declared, maxBlock, maxFrame );
	}

	public override IAudioDecoder Open() => new FlacDecoder( this );

	// The header's total (0 for "unknown", or simply wrong) never sizes a decode: the length is measured from the last frame
	// whose CRC-16 matches and after which only tags or zero padding follow.
	long MeasureLength( ReadOnlySpan<byte> data, long declared, int maxBlock, int maxFrame )
	{
		var channels = Channels;
		var blockLimit = maxBlock >= 16 ? maxBlock : 65535;
		var window = maxFrame > 0 ? maxFrame : 64 + (long)channels * (blockLimit * (SourceBitsPerSample + 1L) / 8 + 64);
		var budget = 4L * data.Length + (1 << 22);
		long work = 0;
		var blocks = new int[channels][];
		long found = -1;
		var foundAt = -1;
		var clean = false;
		for ( var at = data.Length - 2; at >= FirstFrame; at-- )
		{
			if ( data[at] != 0xFF || (data[at + 1] & 0xFE) != 0xF8 ) continue;
			if ( foundAt >= 0 && foundAt - at > window ) break;
			if ( !FlacDecoder.TryReadHeader( data, at, SourceBitsPerSample, out var header ) || header.Channels != channels || header.BlockSize > blockLimit ) continue;
			var first = header.Variable ? header.Number : NominalBlock > 0 ? header.Number * NominalBlock : -1;
			if ( first < 0 ) continue;
			for ( var c = 0; c < channels; c++ )
				if ( blocks[c] is null || blocks[c].Length < header.BlockSize ) blocks[c] = new int[Math.Max( header.BlockSize, 4096 )];
			var ok = FlacDecoder.TryDecodeFrame( data, at, header, blocks, out var end ) && FlacDecoder.FrameCrcMatches( data, at, end );
			work += (end > at ? end - at : 0) + (long)header.BlockSize * channels / 16 + 64;
			if ( !ok )
			{
				if ( work > budget ) break;
				continue;
			}
			if ( foundAt < 0 ) { found = first + header.BlockSize; foundAt = at; }
			if ( EndsCleanly( data, end ) )
			{
				found = first + header.BlockSize;
				clean = true;
				break;
			}
		}
		if ( found <= 0 ) return -1;
		var plausible = declared > 0 && declared > found - 65536 && declared <= (clean ? found : found + 65536);
		return plausible ? declared : found;
	}

	static bool EndsCleanly( ReadOnlySpan<byte> data, int end )
	{
		var length = data.Length;
		if ( length - end >= 128 && data.Slice( length - 128, 3 ).SequenceEqual( "TAG"u8 ) ) length -= 128;
		if ( length - end >= 32 && data.Slice( length - 32, 8 ).SequenceEqual( "APETAGEX"u8 ) )
		{
			// APEv2 footer: the tag's size counts its items and the footer.
			var size = BinaryPrimitives.ReadUInt32LittleEndian( data[(length - 20)..] );
			if ( size <= length - end ) length -= (int)size;
		}
		if ( length <= end ) return true;
		var rest = data[end..length];
		if ( rest.StartsWith( "APETAGEX"u8 ) || rest.StartsWith( "ID3"u8 ) || rest.StartsWith( "LYRICSBEGIN"u8 ) ) return true;
		return !rest.ContainsAnyExcept( (byte)0 );
	}
}

internal readonly record struct FlacFrameHeader( bool Variable, int BlockSize, long Number, int Assignment, int Channels, int BitsPerSample, int End );

public sealed class FlacDecoder : IAudioDecoder, IGuardedDecoder
{
	readonly ReadOnlyMemory<byte> _file;
	readonly int _firstFrame;
	readonly int _bitsPerSample;
	readonly int _nominalBlock;
	readonly (long Sample, long Offset)[] _seekPoints;

	int _offset;
	long _framePosition;
	readonly int[][] _block;
	int _blockSize;
	int _blockRead;
	bool _ended;
	long _frameCount;
	long _headerSample;

	public int SampleRate { get; }
	public int Channels { get; }
	public long FrameCount => _frameCount;
	public SourceEncoding Encoding => SourceEncoding.Flac;
	public int SourceBitsPerSample => _bitsPerSample;
	public long Position => _framePosition + _blockRead;

	public static bool IsFlac( ReadOnlySpan<byte> data ) => FindMarker( data ) >= 0;

	public FlacDecoder( ReadOnlyMemory<byte> file ) : this( new FlacFile( file ) ) { }

	public FlacDecoder( FlacFile file )
	{
		_file = file.Data;
		_firstFrame = file.FirstFrame;
		_seekPoints = file.SeekPoints;
		_bitsPerSample = file.SourceBitsPerSample;
		_nominalBlock = file.NominalBlock;
		SampleRate = file.SampleRate;
		Channels = file.Channels;
		_frameCount = file.FrameCount;
		_offset = _firstFrame;
		_block = new int[Channels][];
	}

	// Some taggers put an ID3v2 tag before "fLaC".
	internal static int FindMarker( ReadOnlySpan<byte> data )
	{
		var start = 0;
		if ( data.Length >= 10 && data[..3].SequenceEqual( "ID3"u8 ) )
			start = 10 + (data[6] << 21 | data[7] << 14 | data[8] << 7 | data[9]);
		return data.Length >= start + 4 && data.Slice( start, 4 ).SequenceEqual( "fLaC"u8 ) ? start : -1;
	}

	public void Dispose() { }

	bool _failed;

	bool IGuardedDecoder.Failed => _failed;

	public int Read( Span<float> destination )
	{
		if ( _failed ) return 0;
		try
		{
			return ReadCore( destination );
		}
		catch ( Exception )
		{
			_failed = true;
			return 0;
		}
	}

	public void Seek( long frame )
	{
		if ( _failed ) return;
		try
		{
			SeekCore( frame );
		}
		catch ( Exception )
		{
			_failed = true;
		}
	}

	int ReadCore( Span<float> destination )
	{
		var frames = destination.Length / Channels;
		var written = 0;
		var scale = 1f / (1L << (_bitsPerSample - 1));
		while ( written < frames )
		{
			if ( _blockRead >= _blockSize && !NextBlock() ) break;
			var take = Math.Min( frames - written, _blockSize - _blockRead );
			for ( var c = 0; c < Channels; c++ )
			{
				var src = _block[c];
				for ( var i = 0; i < take; i++ ) destination[(written + i) * Channels + c] = src[_blockRead + i] * scale;
			}
			_blockRead += take;
			written += take;
		}
		return written;
	}

	void SeekCore( long frame )
	{
		if ( frame < 0 ) frame = 0;
		if ( _frameCount > 0 && frame > _frameCount ) frame = _frameCount;

		var restartSample = 0L;
		var restartOffset = _firstFrame;
		foreach ( var (sample, offset) in _seekPoints )
		{
			if ( sample <= frame && sample >= restartSample && _firstFrame + offset < _file.Length )
			{
				restartSample = sample;
				restartOffset = (int)(_firstFrame + offset);
			}
		}

		var current = _framePosition;
		if ( !(_blockSize > 0 && current <= frame && current >= restartSample) )
		{
			_offset = restartOffset;
			_framePosition = restartSample;
			_blockSize = 0;
			_blockRead = 0;
			_ended = false;
			// A seek point whose frame says it starts elsewhere is wrong: read forward from the first frame instead.
			if ( (!NextBlock() || _headerSample != restartSample) && restartSample != 0 )
			{
				_offset = _firstFrame;
				_framePosition = 0;
				_blockSize = 0;
				_ended = false;
				if ( !NextBlock() ) return;
			}
			else if ( _blockSize == 0 ) return;
		}
		else
		{
			_blockRead = 0;
		}

		while ( _framePosition + _blockSize <= frame )
		{
			if ( !NextBlock() ) return;
		}
		_blockRead = (int)(frame - _framePosition);
	}

	bool NextBlock()
	{
		if ( _ended ) return false;
		var start = _framePosition + _blockSize;
		var data = _file.Span;
		if ( !TryReadHeader( data, _offset, _bitsPerSample, out var header ) || header.Channels != Channels )
		{
			End( start );
			return false;
		}
		for ( var c = 0; c < Channels; c++ )
			if ( _block[c] is null || _block[c].Length < header.BlockSize ) _block[c] = new int[Math.Max( header.BlockSize, 4096 )];
		if ( !TryDecodeFrame( data, _offset, header, _block, out var end ) )
		{
			End( start );
			return false;
		}
		_offset = end;
		_blockSize = header.BlockSize;
		_headerSample = header.Variable ? header.Number : header.Number * (_nominalBlock > 0 ? _nominalBlock : header.BlockSize);

		_framePosition = start;
		_blockRead = 0;
		if ( _frameCount > 0 && _framePosition + _blockSize > _frameCount )
			_blockSize = (int)Math.Max( 0, _frameCount - _framePosition );
		if ( _blockSize == 0 ) _ended = true;
		return _blockSize > 0;
	}

	void End( long at )
	{
		_ended = true;
		_blockSize = 0;
		_blockRead = 0;
		_framePosition = at;
		if ( _frameCount < 0 ) _frameCount = at;
	}

	// The CRC-8 check keeps a stray sync pattern in audio data from passing for a frame.
	internal static bool TryReadHeader( ReadOnlySpan<byte> data, int offset, int streamBits, out FlacFrameHeader header )
	{
		header = default;
		if ( offset < 0 || offset + 2 > data.Length || data[offset] != 0xFF || (data[offset + 1] & 0xFE) != 0xF8 ) return false;
		var r = new BitReader( data, offset );
		r.Read( 15 );
		var variable = r.Read( 1 ) != 0;
		var blockCode = (int)r.Read( 4 );
		var rateCode = (int)r.Read( 4 );
		var assignment = (int)r.Read( 4 );
		var sizeCode = (int)r.Read( 3 );
		if ( r.Read( 1 ) != 0 || blockCode == 0 || rateCode == 15 || sizeCode == 3 || assignment > 10 ) return false;
		if ( !TryReadNumber( ref r, out var number ) ) return false;
		var blockSize = blockCode switch
		{
			1 => 192,
			>= 2 and <= 5 => 576 << (blockCode - 2),
			6 => (int)r.Read( 8 ) + 1,
			7 => (int)r.Read( 16 ) + 1,
			_ => 256 << (blockCode - 8),
		};
		if ( rateCode == 12 ) r.Read( 8 );
		else if ( rateCode is 13 or 14 ) r.Read( 16 );
		if ( r.Overrun ) return false;
		var end = r.BytePosition;
		if ( end >= data.Length || Crc8( data[offset..end] ) != data[end] ) return false;
		var bits = sizeCode switch { 0 => streamBits, 1 => 8, 2 => 12, 4 => 16, 5 => 20, 6 => 24, _ => 32 };
		header = new FlacFrameHeader( variable, blockSize, number, assignment, assignment < 8 ? assignment + 1 : 2, bits, end + 1 );
		return true;
	}

	static bool TryReadNumber( ref BitReader r, out long value )
	{
		value = 0;
		var first = (int)r.Read( 8 );
		var extra = 0;
		while ( extra < 8 && (first & (0x80 >> extra)) != 0 ) extra++;
		if ( extra is 1 or 8 ) return false;
		value = extra == 0 ? first : first & (0x3F >> (extra - 1));
		for ( var i = 1; i < extra; i++ )
		{
			var next = r.Read( 8 );
			if ( (next & 0xC0) != 0x80 ) return false;
			value = (value << 6) | (next & 0x3F);
		}
		return !r.Overrun;
	}

	internal static bool TryDecodeFrame( ReadOnlySpan<byte> data, int offset, FlacFrameHeader header, int[][] blocks, out int end )
	{
		end = header.End;
		var r = new BitReader( data, header.End );
		var blockSize = header.BlockSize;
		var assignment = header.Assignment;
		for ( var c = 0; c < header.Channels; c++ )
		{
			// The side channel carries one extra bit.
			var extra = (assignment == 8 && c == 1) || (assignment == 9 && c == 0) || (assignment == 10 && c == 1) ? 1 : 0;
			var bps = header.BitsPerSample + extra;
			if ( bps > 32 ) return false; // 33-bit side channels are not supported
			if ( !TryDecodeSubframe( ref r, blocks[c].AsSpan( 0, blockSize ), bps ) ) return false;
		}

		var a = blocks[0].AsSpan( 0, blockSize );
		var b = header.Channels > 1 ? blocks[1].AsSpan( 0, blockSize ) : default;
		switch ( assignment )
		{
			case 8: // left, side
				for ( var i = 0; i < blockSize; i++ ) b[i] = a[i] - b[i];
				break;
			case 9: // side, right
				for ( var i = 0; i < blockSize; i++ ) a[i] += b[i];
				break;
			case 10: // mid, side
				for ( var i = 0; i < blockSize; i++ )
				{
					long side = b[i];
					var mid = ((long)a[i] << 1) | (side & 1);
					a[i] = (int)((mid + side) >> 1);
					b[i] = (int)((mid - side) >> 1);
				}
				break;
		}

		r.AlignToByte();
		r.Read( 16 ); // frame CRC-16
		if ( r.Overrun ) return false;
		end = r.BytePosition;
		return true;
	}

	internal static bool FrameCrcMatches( ReadOnlySpan<byte> data, int offset, int end )
	{
		if ( end - offset < 2 || end > data.Length ) return false;
		return Crc16( data[offset..(end - 2)] ) == BinaryPrimitives.ReadUInt16BigEndian( data[(end - 2)..] );
	}

	static readonly ushort[] Crc16Table = BuildCrc16();

	static ushort[] BuildCrc16()
	{
		var t = new ushort[256];
		for ( var i = 0; i < 256; i++ )
		{
			var crc = (ushort)(i << 8);
			for ( var b = 0; b < 8; b++ ) crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x8005 : crc << 1);
			t[i] = crc;
		}
		return t;
	}

	static ushort Crc16( ReadOnlySpan<byte> data )
	{
		ushort crc = 0;
		foreach ( var x in data ) crc = (ushort)((crc << 8) ^ Crc16Table[(crc >> 8) ^ x]);
		return crc;
	}

	static byte Crc8( ReadOnlySpan<byte> data )
	{
		byte crc = 0;
		foreach ( var b in data )
		{
			crc ^= b;
			for ( var i = 0; i < 8; i++ ) crc = (byte)((crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1);
		}
		return crc;
	}

	static bool TryDecodeSubframe( ref BitReader r, Span<int> output, int bps )
	{
		if ( r.Read( 1 ) != 0 ) return false; // padding bit
		var type = (int)r.Read( 6 );
		var wasted = 0;
		if ( r.Read( 1 ) != 0 )
		{
			wasted = 1;
			while ( r.Read( 1 ) == 0 && !r.Overrun ) wasted++;
			bps -= wasted;
			if ( bps <= 0 ) return false;
		}
		if ( r.Overrun ) return false;

		if ( type == 0 )
		{
			output.Fill( r.ReadSigned( bps ) );
		}
		else if ( type == 1 )
		{
			for ( var i = 0; i < output.Length; i++ ) output[i] = r.ReadSigned( bps );
		}
		else if ( type is >= 8 and <= 12 )
		{
			var order = type - 8;
			if ( order > output.Length ) return false;
			for ( var i = 0; i < order; i++ ) output[i] = r.ReadSigned( bps );
			if ( !TryReadResidual( ref r, output, order ) ) return false;
			RestoreFixed( output, order );
		}
		else if ( type >= 32 )
		{
			var order = type - 31;
			if ( order > output.Length ) return false;
			for ( var i = 0; i < order; i++ ) output[i] = r.ReadSigned( bps );
			var precision = (int)r.Read( 4 ) + 1;
			if ( precision == 16 ) return false;
			var shift = r.ReadSigned( 5 );
			if ( shift < 0 ) return false;
			Span<int> coefs = stackalloc int[order];
			for ( var i = 0; i < order; i++ ) coefs[i] = r.ReadSigned( precision );
			if ( !TryReadResidual( ref r, output, order ) ) return false;
			RestoreLpc( output, coefs, shift );
		}
		else
		{
			return false; // reserved subframe type
		}

		if ( r.Overrun ) return false;
		if ( wasted > 0 )
			for ( var i = 0; i < output.Length; i++ ) output[i] <<= wasted;
		return true;
	}

	static bool TryReadResidual( ref BitReader r, Span<int> output, int order )
	{
		var method = (int)r.Read( 2 );
		if ( method > 1 ) return false;
		var paramBits = method == 0 ? 4 : 5;
		var escape = method == 0 ? 15 : 31;
		var partitionOrder = (int)r.Read( 4 );
		var partitions = 1 << partitionOrder;
		var perPartition = output.Length >> partitionOrder;
		if ( (perPartition < order && partitions > 1) || perPartition == 0 || (output.Length & (partitions - 1)) != 0 ) return false;

		var i = order;
		for ( var p = 0; p < partitions; p++ )
		{
			var count = p == 0 ? perPartition - order : perPartition;
			var param = (int)r.Read( paramBits );
			if ( param == escape )
			{
				var bits = (int)r.Read( 5 );
				for ( var k = 0; k < count; k++ ) output[i++] = bits == 0 ? 0 : r.ReadSigned( bits );
			}
			else
			{
				for ( var k = 0; k < count; k++ )
				{
					var q = r.ReadUnary();
					var v = (q << param) | (param > 0 ? r.Read( param ) : 0);
					output[i++] = (int)(v >> 1) ^ -(int)(v & 1);
				}
			}
			if ( r.Overrun ) return false;
		}
		return true;
	}

	static void RestoreFixed( Span<int> s, int order )
	{
		switch ( order )
		{
			case 1: for ( var i = 1; i < s.Length; i++ ) s[i] += s[i - 1]; break;
			case 2: for ( var i = 2; i < s.Length; i++ ) s[i] += 2 * s[i - 1] - s[i - 2]; break;
			case 3: for ( var i = 3; i < s.Length; i++ ) s[i] += 3 * s[i - 1] - 3 * s[i - 2] + s[i - 3]; break;
			case 4: for ( var i = 4; i < s.Length; i++ ) s[i] += 4 * s[i - 1] - 6 * s[i - 2] + 4 * s[i - 3] - s[i - 4]; break;
		}
	}

	static void RestoreLpc( Span<int> s, ReadOnlySpan<int> coefs, int shift )
	{
		var order = coefs.Length;
		for ( var i = order; i < s.Length; i++ )
		{
			long sum = 0;
			for ( var j = 0; j < order; j++ ) sum += (long)coefs[j] * s[i - 1 - j];
			s[i] += (int)(sum >> shift);
		}
	}

	ref struct BitReader( ReadOnlySpan<byte> data, int byteOffset )
	{
		readonly ReadOnlySpan<byte> _data = data;
		readonly long _end = (long)data.Length * 8;
		long _bit = (long)byteOffset * 8;

		public readonly bool Overrun => _bit > _end;

		public readonly int BytePosition => (int)Math.Min( int.MaxValue, (_bit + 7) >> 3 );

		public void AlignToByte() => _bit = (_bit + 7) & ~7L;

		public uint Read( int count )
		{
			if ( count == 0 ) return 0;
			if ( _bit + count > _end ) { _bit = _end + 1; return 0; }
			uint value = 0;
			while ( count > 0 )
			{
				var b = _data[(int)(_bit >> 3)];
				var used = (int)(_bit & 7);
				var avail = 8 - used;
				var take = Math.Min( avail, count );
				var bits = (uint)(b >> (avail - take)) & ((1u << take) - 1);
				value = (value << take) | bits;
				count -= take;
				_bit += take;
			}
			return value;
		}

		public int ReadSigned( int count )
		{
			if ( count == 0 ) return 0;
			if ( count == 32 ) return (int)Read( 32 );
			var v = (int)Read( count );
			return (v << (32 - count)) >> (32 - count);
		}

		public uint ReadUnary()
		{
			uint count = 0;
			while ( _bit < _end )
			{
				var b = _data[(int)(_bit >> 3)];
				var used = (int)(_bit & 7);
				var rest = (byte)(b << used);
				if ( rest != 0 )
				{
					var zeros = System.Numerics.BitOperations.LeadingZeroCount( (uint)rest ) - 24;
					count += (uint)zeros;
					_bit += zeros + 1;
					return count;
				}
				count += (uint)(8 - used);
				_bit += 8 - used;
			}
			_bit = _end + 1;
			return 0;
		}
	}
}

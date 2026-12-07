using System.Buffers.Binary;
using NLayer;

namespace Frtbox.Audio.Decoding;

// With LAME's Xing/Info header the encoder's and decoder's lead-in and the end padding are trimmed, so the sound starts and ends where its source did.
public sealed class Mp3File : PreparedAudio
{
	// Delay the MP3 synthesis filter bank adds, which LAME's delay figure leaves out.
	const int DecoderDelay = 529;

	internal readonly ReadOnlyMemory<byte> Data;
	internal readonly (int Offset, int Length)[] Frames;
	internal readonly int SamplesPerFrame;
	internal readonly long Skip;

	public override int SampleRate { get; }
	public override int Channels { get; }
	public override long FrameCount { get; }
	public override SourceEncoding Encoding => SourceEncoding.Mp3;
	public override int SourceBitsPerSample => 16;

	public bool IsGapless { get; }

	internal override bool SeeksInBoundedWork => true;

	public Mp3File( ReadOnlyMemory<byte> file )
	{
		Data = file;
		var data = file.Span;
		var pos = FindFrame( data, SkipId3( data ), requireNext: true );
		if ( pos < 0 ) throw new AudioFormatException( "No MPEG audio frame in this file" );

		var first = Header.Parse( data[pos..] );
		SampleRate = first.SampleRate;
		Channels = first.Channels;
		SamplesPerFrame = first.SamplesPerFrame;

		var gapless = ReadGapless( data.Slice( pos, Math.Min( first.Length, data.Length - pos ) ), first, out var declaredFrames, out var delay, out var padding, out var isInfoFrame );
		if ( isInfoFrame ) pos += first.Length;

		var frames = new List<(int, int)>();
		while ( pos >= 0 && pos + 4 <= data.Length )
		{
			var h = Header.Parse( data[pos..] );
			// A frame that changes rate, layer or channel count can't join this stream: resync past it.
			if ( !h.Valid || h.SampleRate != SampleRate || h.Layer != first.Layer || h.Channels != Channels )
			{
				pos = FindFrame( data, pos + 1, requireNext: true );
				continue;
			}
			if ( pos + h.Length > data.Length ) break;
			frames.Add( (pos, h.Length) );
			pos += h.Length;
		}
		if ( frames.Count == 0 ) throw new AudioFormatException( "MP3 has no audio frames" );
		Frames = frames.ToArray();

		var decoded = (long)Frames.Length * SamplesPerFrame;
		if ( gapless && declaredFrames > 0 )
		{
			Skip = delay + DecoderDelay;
			FrameCount = Math.Clamp( declaredFrames * SamplesPerFrame - delay - padding, 0, Math.Max( 0, decoded - Skip ) );
			IsGapless = true;
		}
		else
		{
			FrameCount = decoded;
		}
	}

	public override IAudioDecoder Open() => new Mp3Decoder( this );

	internal static int SkipId3( ReadOnlySpan<byte> data )
	{
		var pos = 0;
		while ( data.Length >= pos + 10 && data.Slice( pos, 3 ).SequenceEqual( "ID3"u8 ) )
		{
			var size = data[pos + 6] << 21 | data[pos + 7] << 14 | data[pos + 8] << 7 | data[pos + 9];
			pos += 10 + size + ((data[pos + 5] & 0x10) != 0 ? 10 : 0);
		}
		return pos;
	}

	internal static int FindFrame( ReadOnlySpan<byte> data, int start, bool requireNext )
	{
		for ( var pos = Math.Max( 0, start ); pos + 4 <= data.Length; pos++ )
		{
			if ( data[pos] != 0xFF ) continue;
			var h = Header.Parse( data[pos..] );
			if ( !h.Valid ) continue;
			if ( !requireNext ) return pos;
			var next = pos + h.Length;
			if ( next + 4 > data.Length ) return pos;
			var n = Header.Parse( data[next..] );
			if ( n.Valid && n.SampleRate == h.SampleRate && n.Layer == h.Layer ) return pos;
		}
		return -1;
	}

	static bool ReadGapless( ReadOnlySpan<byte> frame, Header h, out long frames, out int delay, out int padding, out bool isInfoFrame )
	{
		frames = 0; delay = 0; padding = 0; isInfoFrame = false;
		if ( h.Layer != 3 ) return false;
		var sideInfo = h.Version == 1 ? (h.Channels == 1 ? 17 : 32) : (h.Channels == 1 ? 9 : 17);
		var x = 4 + (h.HasCrc ? 2 : 0) + sideInfo;
		if ( frame.Length < x + 8 ) return false;
		var tag = frame.Slice( x, 4 );
		if ( !tag.SequenceEqual( "Xing"u8 ) && !tag.SequenceEqual( "Info"u8 ) ) return false;
		isInfoFrame = true;

		var flags = BinaryPrimitives.ReadUInt32BigEndian( frame[(x + 4)..] );
		var p = x + 8;
		if ( (flags & 1) != 0 && frame.Length >= p + 4 ) { frames = BinaryPrimitives.ReadUInt32BigEndian( frame[p..] ); p += 4; }
		if ( (flags & 2) != 0 ) p += 4;
		if ( (flags & 4) != 0 ) p += 100;
		if ( (flags & 8) != 0 ) p += 4;
		if ( frames == 0 || frame.Length < p + 24 ) return false;
		var lame = frame.Slice( p, 24 );
		if ( !lame[..4].SequenceEqual( "LAME"u8 ) && !lame[..4].SequenceEqual( "Lavc"u8 ) && !lame[..4].SequenceEqual( "Lavf"u8 ) ) return false;

		delay = lame[21] << 4 | lame[22] >> 4;
		padding = (lame[22] & 0xF) << 8 | lame[23];
		return true;
	}

	internal readonly record struct Header( bool Valid, int Version, int Layer, int SampleRate, int Bitrate, int Channels, int Length, int SamplesPerFrame, bool HasCrc, uint Bits )
	{
		// kbps by [version 1 or 2][layer - 1][index]; MPEG-2.5 uses the MPEG-2 rows.
		static readonly int[][][] Bitrates =
		[
			[
				[0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448],
				[0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384],
				[0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320],
			],
			[
				[0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256],
				[0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160],
				[0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160],
			],
		];

		public static Header Parse( ReadOnlySpan<byte> h )
		{
			if ( h.Length < 4 || h[0] != 0xFF || (h[1] & 0xE0) != 0xE0 ) return default;
			var versionBits = (h[1] >> 3) & 3;
			var layerBits = (h[1] >> 1) & 3;
			var bitrateIndex = h[2] >> 4;
			var rateIndex = (h[2] >> 2) & 3;
			if ( versionBits == 1 || layerBits == 0 || bitrateIndex is 0 or 15 || rateIndex == 3 ) return default;

			var version = versionBits == 3 ? 1 : versionBits == 2 ? 2 : 25;
			var layer = 4 - layerBits;
			var rate = rateIndex switch { 0 => 44100, 1 => 48000, _ => 32000 } / (version == 1 ? 1 : version == 2 ? 2 : 4);
			var bitrate = Bitrates[version == 1 ? 0 : 1][layer - 1][bitrateIndex] * 1000;
			var pad = (h[2] >> 1) & 1;
			var samples = layer == 1 ? 384 : layer == 3 && version != 1 ? 576 : 1152;
			var length = layer == 1 ? (12 * bitrate / rate + pad) * 4 : samples / 8 * bitrate / rate + pad;
			var channels = (h[3] >> 6) == 3 ? 1 : 2;
			return new Header( true, version, layer, rate, bitrate, channels, length, samples, (h[1] & 1) == 0, BinaryPrimitives.ReadUInt32BigEndian( h ) );
		}
	}
}

public sealed class Mp3Decoder : IAudioDecoder, IGuardedDecoder
{
	// Covers the 511-byte bit reservoir at the lowest bitrates.
	const int SeekPreRoll = 10;

	readonly Mp3File _file;
	readonly (int Offset, int Length)[] _frames;
	readonly MpegFrameDecoder _decoder = new();
	readonly Mp3Frame _frame;
	readonly float[] _pcm = new float[1152 * 2];
	readonly int _samplesPerFrame;
	readonly long _skip;
	readonly long _total;

	int _nextFrame;
	long _pcmStart;
	int _pcmFrames;
	int _pcmRead;
	long _position;

	public static bool IsMp3( ReadOnlySpan<byte> data )
	{
		var start = Mp3File.SkipId3( data );
		return Mp3File.FindFrame( data, start, requireNext: true ) == start;
	}

	public Mp3Decoder( ReadOnlyMemory<byte> file ) : this( new Mp3File( file ) ) { }

	public Mp3Decoder( Mp3File file )
	{
		_file = file;
		_frames = file.Frames;
		_frame = new Mp3Frame( file.Data );
		_samplesPerFrame = file.SamplesPerFrame;
		_skip = file.Skip;
		_total = file.FrameCount;
		SampleRate = file.SampleRate;
		Channels = file.Channels;
		Seek( 0 );
	}

	public bool IsGapless => _file.IsGapless;

	public int SampleRate { get; }
	public int Channels { get; }
	public long FrameCount => _total;
	public SourceEncoding Encoding => SourceEncoding.Mp3;
	public int SourceBitsPerSample => 16;
	public long Position => _position;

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
		var frames = (int)Math.Min( destination.Length / Channels, _total - _position );
		var written = 0;
		while ( written < frames )
		{
			if ( _pcmRead >= _pcmFrames && !DecodeNext() ) break;
			var take = Math.Min( frames - written, _pcmFrames - _pcmRead );
			_pcm.AsSpan( _pcmRead * Channels, take * Channels ).CopyTo( destination[(written * Channels)..] );
			_pcmRead += take;
			written += take;
		}
		_position += written;
		return written;
	}

	bool DecodeNext()
	{
		if ( _nextFrame >= _frames.Length ) return false;
		var (offset, length) = _frames[_nextFrame++];
		_frame.Set( offset, length );
		int floats;
		try
		{
			floats = _decoder.DecodeFrame( _frame, _pcm, 0 );
		}
		catch ( Exception )
		{
			// Whatever a damaged frame makes NLayer throw, the frame plays as silence.
			floats = 0;
		}

		_pcmStart += _pcmFrames;
		if ( floats <= 0 || floats > _pcm.Length )
		{
			Array.Clear( _pcm );
			floats = _samplesPerFrame * Channels;
		}
		_pcmFrames = floats / Channels;
		_pcmRead = 0;
		return true;
	}

	void SeekCore( long frame )
	{
		frame = Math.Clamp( frame, 0, _total );
		var target = frame + _skip;
		var index = (int)Math.Min( target / _samplesPerFrame, _frames.Length );
		var start = Math.Max( 0, index - SeekPreRoll );

		_decoder.Reset();
		_nextFrame = start;
		_pcmStart = (long)start * _samplesPerFrame;
		_pcmFrames = 0;
		_pcmRead = 0;
		while ( _pcmStart + _pcmFrames <= target && DecodeNext() ) { }
		_pcmRead = (int)Math.Clamp( target - _pcmStart, 0, _pcmFrames );
		_position = frame;
	}

	public void Dispose() { }

	sealed class Mp3Frame( ReadOnlyMemory<byte> data ) : IMpegFrame
	{
		int _start, _length, _read;
		ulong _bucket;
		int _bits;
		Mp3File.Header _h;

		public void Set( int offset, int length )
		{
			_start = offset;
			_length = length;
			_h = Mp3File.Header.Parse( data.Span[offset..] );
			Reset();
		}

		public int SampleRate => _h.SampleRate;
		public int SampleRateIndex => (int)(_h.Bits >> 10) & 3;
		public int FrameLength => _length;
		public int BitRate => _h.Bitrate;
		public MpegVersion Version => _h.Version switch { 1 => MpegVersion.Version1, 2 => MpegVersion.Version2, _ => MpegVersion.Version25 };
		public MpegLayer Layer => (MpegLayer)_h.Layer;
		public MpegChannelMode ChannelMode => (MpegChannelMode)((_h.Bits >> 6) & 3);
		public int ChannelModeExtension => (int)(_h.Bits >> 4) & 3;
		public int SampleCount => _h.SamplesPerFrame;
		public int BitRateIndex => (int)(_h.Bits >> 12) & 0xF;
		public bool IsCopyrighted => (_h.Bits & 8) != 0;
		public bool HasCrc => _h.HasCrc;
		public bool IsCorrupted => false;

		public void Reset()
		{
			_read = 4 + (_h.HasCrc ? 2 : 0);
			_bucket = 0;
			_bits = 0;
		}

		public int ReadBits( int bitCount )
		{
			while ( _bits < bitCount )
			{
				if ( _read >= _length ) throw new EndOfStreamException();
				_bucket = (_bucket << 8) | data.Span[_start + _read++];
				_bits += 8;
			}
			var value = (int)((_bucket >> (_bits - bitCount)) & ((1UL << bitCount) - 1));
			_bits -= bitCount;
			return value;
		}
	}
}

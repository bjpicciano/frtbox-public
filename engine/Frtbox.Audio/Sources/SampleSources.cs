using System.Buffers.Binary;
using Frtbox.Audio.Decoding;

namespace Frtbox.Audio;

// One cursor per voice, used by one thread at a time.
internal interface ISampleCursor : IDisposable
{
	long Position { get; }

	void Seek( long frame );

	// Fewer than asked at the end of the data or of the loop region, or when a stream hasn't the data yet (EndOfData tells which).
	int Read( Span<float> destination );

	// Nothing more will come without a seek: the end of the data, or a decoder that failed.
	bool EndOfData { get; }

	bool Failed => false;

	bool RandomAccess => true;

	bool SeekPending => false;

	// Lets a cursor that reads ahead read through the wrap. End is exclusive; -1, -1 for none.
	void SetLoop( long start, long end ) { }
}

internal abstract class SampleData
{
	public abstract int Channels { get; }
	public abstract long Frames { get; }
	public abstract ISampleCursor OpenCursor();
}

internal sealed class PcmData : SampleData
{
	readonly short[]? _s16;
	readonly byte[]? _u8;
	readonly float[]? _f32;
	readonly int _channels;
	readonly long _frames;

	PcmData( int channels, long frames, short[]? s16, byte[]? u8, float[]? f32 )
	{
		_channels = channels;
		_frames = frames;
		_s16 = s16;
		_u8 = u8;
		_f32 = f32;
	}

	public static PcmData FromInt16( short[] samples, int channels ) => new( channels, samples.Length / channels, samples, null, null );
	public static PcmData FromUInt8( byte[] samples, int channels ) => new( channels, samples.Length / channels, null, samples, null );
	public static PcmData FromFloat( float[] samples, int channels ) => new( channels, samples.Length / channels, null, null, samples );

	public static PcmData FromInt16Bytes( ReadOnlySpan<byte> data, int channels, long frames )
	{
		var s = new short[frames * channels];
		for ( var i = 0; i < s.Length; i++ ) s[i] = BinaryPrimitives.ReadInt16LittleEndian( data[(i * 2)..] );
		return FromInt16( s, channels );
	}

	public static PcmData FromDecoded( float[] samples, int channels, int sourceBits )
	{
		if ( sourceBits > 16 ) return FromFloat( samples, channels );
		var s = new short[samples.Length];
		for ( var i = 0; i < s.Length; i++ ) s[i] = ToInt16( samples[i] );
		return FromInt16( s, channels );
	}

	public static short ToInt16( float v ) => (short)Math.Clamp( (int)MathF.Round( v * 32768f ), short.MinValue, short.MaxValue );

	public override int Channels => _channels;
	public override long Frames => _frames;
	public bool IsFloat => _f32 is not null;
	public bool IsUInt8 => _u8 is not null;
	public long MemoryBytes => _s16 is not null ? _s16.Length * 2L : _u8 is not null ? _u8.Length : _f32!.Length * 4L;

	public override ISampleCursor OpenCursor() => new Cursor( this );

	// 8-bit samples widen by repeating the byte, as the native engine's export did (0xE0 becomes 0x6060), so full scale stays full scale.
	public short[] ToInt16()
	{
		if ( _s16 is not null ) return (short[])_s16.Clone();
		if ( _u8 is not null ) return Array.ConvertAll( _u8, v => { var x = v ^ 0x80; return (short)(x << 8 | x); } );
		return Array.ConvertAll( _f32!, ToInt16 );
	}

	sealed class Cursor( PcmData data ) : ISampleCursor
	{
		long _position;

		public long Position => _position;
		public bool EndOfData => _position >= data._frames;
		public void Seek( long frame ) => _position = Math.Clamp( frame, 0, data._frames );
		public void Dispose() { }

		public int Read( Span<float> destination )
		{
			var ch = data._channels;
			var frames = (int)Math.Min( destination.Length / ch, data._frames - _position );
			if ( frames <= 0 ) return 0;
			var start = (int)(_position * ch);
			var n = frames * ch;
			if ( data._s16 is { } s16 )
			{
				var src = s16.AsSpan( start, n );
				for ( var i = 0; i < n; i++ ) destination[i] = src[i] * (1f / 32768);
			}
			else if ( data._u8 is { } u8 )
			{
				var src = u8.AsSpan( start, n );
				for ( var i = 0; i < n; i++ ) destination[i] = (src[i] - 128) * (1f / 128);
			}
			else
			{
				data._f32.AsSpan( start, n ).CopyTo( destination );
			}
			_position += frames;
			return frames;
		}
	}
}

internal sealed class EncodedData( ReadOnlyMemory<byte> file, PreparedAudio prepared ) : SampleData
{
	public override int Channels => prepared.Channels;
	public override long Frames => prepared.FrameCount;
	public long MemoryBytes => file.Length;
	public PreparedAudio Prepared => prepared;

	public override ISampleCursor OpenCursor() => new StreamingCursor( prepared );
}

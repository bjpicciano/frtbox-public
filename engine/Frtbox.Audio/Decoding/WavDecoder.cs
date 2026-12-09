using System.Buffers.Binary;

namespace Frtbox.Audio.Decoding;

public sealed class WavDecoder : IAudioDecoder, IGuardedDecoder
{
	readonly WavFile _wav;
	long _position;

	short[]? _block;
	long _blockIndex = -1;
	int _blockFrames;

	public WavDecoder( WavFile wav )
	{
		_wav = wav;
	}

	public WavFile File => _wav;
	public int SampleRate => _wav.SampleRate;
	public int Channels => _wav.Channels;
	public long FrameCount => _wav.FrameCount;
	public SourceEncoding Encoding => _wav.Encoding;
	public int SourceBitsPerSample => _wav.BitsPerSample;
	public long Position => _position;

	public void Seek( long frame ) => _position = Math.Clamp( frame, 0, _wav.FrameCount );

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

	int ReadCore( Span<float> destination )
	{
		var channels = _wav.Channels;
		var frames = (int)Math.Min( destination.Length / channels, _wav.FrameCount - _position );
		if ( frames <= 0 ) return 0;

		var dst = destination[..(frames * channels)];
		var data = _wav.Data.Span;
		var n = frames * channels;

		switch ( _wav.Encoding )
		{
			case SourceEncoding.Pcm8:
				{
					var src = data.Slice( (int)(_position * channels), n );
					for ( var i = 0; i < n; i++ ) dst[i] = (src[i] - 128) * (1f / 128);
					break;
				}
			case SourceEncoding.Pcm16:
				{
					var src = data.Slice( (int)(_position * channels * 2), n * 2 );
					for ( var i = 0; i < n; i++ ) dst[i] = BinaryPrimitives.ReadInt16LittleEndian( src[(i * 2)..] ) * (1f / 32768);
					break;
				}
			case SourceEncoding.Pcm24:
				{
					var src = data.Slice( (int)(_position * channels * 3), n * 3 );
					for ( var i = 0; i < n; i++ )
					{
						var v = src[i * 3] | src[i * 3 + 1] << 8 | (sbyte)src[i * 3 + 2] << 16;
						dst[i] = v * (1f / 8388608);
					}
					break;
				}
			case SourceEncoding.Pcm32:
				{
					var src = data.Slice( (int)(_position * channels * 4), n * 4 );
					for ( var i = 0; i < n; i++ ) dst[i] = BinaryPrimitives.ReadInt32LittleEndian( src[(i * 4)..] ) * (1f / 2147483648f);
					break;
				}
			case SourceEncoding.Float32:
				{
					var src = data.Slice( (int)(_position * channels * 4), n * 4 );
					for ( var i = 0; i < n; i++ ) dst[i] = Finite( BinaryPrimitives.ReadSingleLittleEndian( src[(i * 4)..] ) );
					break;
				}
			case SourceEncoding.Float64:
				{
					var src = data.Slice( (int)(_position * channels * 8), n * 8 );
					for ( var i = 0; i < n; i++ ) dst[i] = Finite( (float)BinaryPrimitives.ReadDoubleLittleEndian( src[(i * 8)..] ) );
					break;
				}
			case SourceEncoding.MuLaw:
				{
					var src = data.Slice( (int)(_position * channels), n );
					for ( var i = 0; i < n; i++ ) dst[i] = G711.MuLaw( src[i] ) * (1f / 32768);
					break;
				}
			case SourceEncoding.ALaw:
				{
					var src = data.Slice( (int)(_position * channels), n );
					for ( var i = 0; i < n; i++ ) dst[i] = G711.ALaw( src[i] ) * (1f / 32768);
					break;
				}
			case SourceEncoding.MsAdpcm:
			case SourceEncoding.ImaAdpcm:
				ReadAdpcm( dst, frames );
				break;
			default:
				throw new AudioFormatException( $"Can't decode {_wav.Encoding}" );
		}

		_position += frames;
		return frames;
	}

	// NaN and infinity would poison every filter downstream. Huge doubles become infinity first.
	static float Finite( float v ) => float.IsFinite( v ) ? v : 0;

	void ReadAdpcm( Span<float> dst, int frames )
	{
		var channels = _wav.Channels;
		var per = _wav.FramesPerBlock;
		var written = 0;
		while ( written < frames )
		{
			var frame = _position + written;
			var blockIndex = frame / per;
			if ( blockIndex != _blockIndex ) DecodeBlock( blockIndex );
			var offset = (int)(frame - blockIndex * per);
			var take = Math.Min( frames - written, _blockFrames - offset );
			if ( take <= 0 ) { dst[(written * channels)..].Clear(); return; }
			var src = _block.AsSpan( offset * channels, take * channels );
			var d = dst.Slice( written * channels, take * channels );
			for ( var i = 0; i < src.Length; i++ ) d[i] = src[i] * (1f / 32768);
			written += take;
		}
	}

	void DecodeBlock( long index )
	{
		var align = _wav.BlockAlign;
		var data = _wav.Data.Span;
		var start = (int)(index * align);
		var block = data.Slice( start, Math.Min( align, data.Length - start ) );
		_block ??= new short[_wav.FramesPerBlock * _wav.Channels];
		_blockFrames = _wav.Encoding == SourceEncoding.MsAdpcm
			? Adpcm.DecodeMs( block, _wav.Channels, _wav.FramesPerBlock, _wav.AdpcmCoefficients, _block )
			: Adpcm.DecodeIma( block, _wav.Channels, _wav.FramesPerBlock, _block );
		_blockIndex = index;
	}
}

internal static class Adpcm
{
	static readonly int[] MsAdaptation = [230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230];

	public static int DecodeMs( ReadOnlySpan<byte> block, int channels, int framesPerBlock, short[] coefficients, Span<short> output )
	{
		var header = 7 * channels;
		if ( block.Length < header ) return 0;

		Span<int> c1 = stackalloc int[channels], c2 = stackalloc int[channels], delta = stackalloc int[channels];
		Span<int> s1 = stackalloc int[channels], s2 = stackalloc int[channels];
		var pairs = coefficients.Length / 2;
		for ( var c = 0; c < channels; c++ )
		{
			var predictor = Math.Min( (int)block[c], pairs - 1 );
			c1[c] = coefficients[predictor * 2];
			c2[c] = coefficients[predictor * 2 + 1];
			delta[c] = BinaryPrimitives.ReadInt16LittleEndian( block[(channels + c * 2)..] );
			s1[c] = BinaryPrimitives.ReadInt16LittleEndian( block[(3 * channels + c * 2)..] );
			s2[c] = BinaryPrimitives.ReadInt16LittleEndian( block[(5 * channels + c * 2)..] );
		}

		// The header holds the first two samples, older one first in time.
		for ( var c = 0; c < channels; c++ )
		{
			output[c] = (short)s2[c];
			if ( framesPerBlock > 1 ) output[channels + c] = (short)s1[c];
		}

		var frames = Math.Min( framesPerBlock, 2 + (block.Length - header) * 2 / channels );
		var nibble = 0;
		for ( var i = 2 * channels; i < frames * channels; i++ )
		{
			var c = i % channels;
			var b = block[header + nibble / 2];
			var code = nibble % 2 == 0 ? b >> 4 : b & 0xF;
			nibble++;

			var predict = (s1[c] * c1[c] + s2[c] * c2[c]) >> 8;
			var signed = code >= 8 ? code - 16 : code;
			var sample = Math.Clamp( predict + signed * delta[c], short.MinValue, short.MaxValue );
			s2[c] = s1[c];
			s1[c] = sample;
			delta[c] = Math.Max( 16, MsAdaptation[code] * delta[c] >> 8 );
			output[i] = (short)sample;
		}

		return frames;
	}

	static readonly int[] ImaIndex = [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];

	static readonly int[] ImaStep =
	[
		7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
		130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060,
		1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484,
		7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
	];

	public static int DecodeIma( ReadOnlySpan<byte> block, int channels, int framesPerBlock, Span<short> output )
	{
		var header = 4 * channels;
		if ( block.Length < header ) return 0;
		output.Clear();

		Span<int> predictor = stackalloc int[channels], index = stackalloc int[channels];
		for ( var c = 0; c < channels; c++ )
		{
			predictor[c] = BinaryPrimitives.ReadInt16LittleEndian( block[(c * 4)..] );
			index[c] = Math.Clamp( (int)block[c * 4 + 2], 0, 88 );
			output[c] = (short)predictor[c];
		}

		var frames = Math.Min( framesPerBlock, 1 + (block.Length - header) * 2 / channels );

		// After the header, each channel in turn contributes 4 bytes: 8 samples, low nibble first.
		var data = block[header..];
		var groups = (frames - 1 + 7) / 8;
		for ( var g = 0; g < groups; g++ )
		{
			for ( var c = 0; c < channels; c++ )
			{
				var at = (g * channels + c) * 4;
				if ( at >= data.Length ) break; // a truncated last block
				var chunk = data.Slice( at, Math.Min( 4, data.Length - at ) );
				for ( var k = 0; k < chunk.Length * 2; k++ )
				{
					var frame = 1 + g * 8 + k;
					if ( frame >= frames ) break;
					var code = k % 2 == 0 ? chunk[k / 2] & 0xF : chunk[k / 2] >> 4;
					var step = ImaStep[index[c]];
					var diff = step >> 3;
					if ( (code & 1) != 0 ) diff += step >> 2;
					if ( (code & 2) != 0 ) diff += step >> 1;
					if ( (code & 4) != 0 ) diff += step;
					if ( (code & 8) != 0 ) diff = -diff;
					predictor[c] = Math.Clamp( predictor[c] + diff, short.MinValue, short.MaxValue );
					index[c] = Math.Clamp( index[c] + ImaIndex[code], 0, 88 );
					output[frame * channels + c] = (short)predictor[c];
				}
			}
		}

		return frames;
	}
}

internal static class G711
{
	public static short MuLaw( byte value )
	{
		var u = ~value & 0xFF;
		var t = ((u & 0x0F) << 3) + 0x84;
		t <<= (u & 0x70) >> 4;
		return (short)((u & 0x80) != 0 ? 0x84 - t : t - 0x84);
	}

	public static short ALaw( byte value )
	{
		var a = value ^ 0x55;
		var t = (a & 0x0F) << 4;
		var seg = (a & 0x70) >> 4;
		t = seg switch
		{
			0 => t + 8,
			1 => t + 0x108,
			_ => (t + 0x108) << (seg - 1),
		};
		return (short)((a & 0x80) != 0 ? t : -t);
	}
}

using Concentus;
using Concentus.Enums;
using Frtbox.Audio.Decoding;

namespace Frtbox.Audio.Voice;

// Not thread safe; one per microphone.
public sealed class OpusVoiceEncoder : IDisposable
{
	readonly IOpusEncoder _encoder;

	static OpusVoiceEncoder() => OpusCodec.UseManagedOnly();

	// sampleRate: 8, 12, 16, 24 or 48 kHz.
	public OpusVoiceEncoder( int sampleRate, int bitrate, int channels = 1 )
	{
		if ( sampleRate is not (8000 or 12000 or 16000 or 24000 or 48000) ) throw new ArgumentOutOfRangeException( nameof( sampleRate ) );
		SampleRate = sampleRate;
		Channels = channels;
		_encoder = OpusCodecFactory.CreateEncoder( sampleRate, channels, OpusApplication.OPUS_APPLICATION_VOIP );
		_encoder.Bitrate = bitrate;
	}

	public int SampleRate { get; }
	public int Channels { get; }

	public int Encode( ReadOnlySpan<float> frame, int frameSamples, Span<byte> destination )
	{
		try
		{
			return _encoder.Encode( frame, frameSamples, destination, destination.Length );
		}
		catch ( Exception e ) when ( e is OpusException or ArgumentException )
		{
			return -1;
		}
	}

	public void Dispose() => (_encoder as IDisposable)?.Dispose();
}

// Keeps state between packets, so one per speaker. Not thread safe.
public sealed class OpusVoiceDecoder : IDisposable
{
	readonly IOpusDecoder _decoder;

	static OpusVoiceDecoder() => OpusCodec.UseManagedOnly();

	// sampleRate: 8, 12, 16, 24 or 48 kHz.
	public OpusVoiceDecoder( int sampleRate, int channels = 1 )
	{
		if ( sampleRate is not (8000 or 12000 or 16000 or 24000 or 48000) ) throw new ArgumentOutOfRangeException( nameof( sampleRate ) );
		if ( channels is not (1 or 2) ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		SampleRate = sampleRate;
		Channels = channels;
		_decoder = OpusCodecFactory.CreateDecoder( sampleRate, channels );
	}

	public int SampleRate { get; }
	public int Channels { get; }

	// Negative for a corrupt packet or too small a buffer, as opus_decode does.
	public int Decode( ReadOnlySpan<byte> packet, Span<short> output, int maxFrames )
	{
		maxFrames = Math.Min( maxFrames, output.Length / Channels );
		if ( maxFrames <= 0 ) return -1;
		try
		{
			return _decoder.Decode( packet, output, maxFrames, false );
		}
		catch ( Exception e ) when ( e is OpusException or ArgumentException or IndexOutOfRangeException )
		{
			return -4; // OPUS_INVALID_PACKET
		}
	}

	public void Dispose() => (_decoder as IDisposable)?.Dispose();
}

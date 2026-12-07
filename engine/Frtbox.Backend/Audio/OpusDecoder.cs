using System;
using Frtbox.Audio.Voice;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed unsafe class OpusDecoder( OpusVoiceDecoder decoder ) : NativeObject, IOpusDecoder
{
	int IOpusDecoder.Decode( IntPtr packet, int bytes, IntPtr samples, int maxFrames )
	{
		if ( samples == IntPtr.Zero || maxFrames <= 0 ) return -1; // OPUS_BAD_ARG
		if ( packet == IntPtr.Zero || bytes <= 0 ) return -4; // OPUS_INVALID_PACKET
		var output = new Span<short>( (void*)samples, maxFrames * decoder.Channels );
		return decoder.Decode( new ReadOnlySpan<byte>( (void*)packet, bytes ), output, maxFrames );
	}

	// opus_decoder_destroy: the wrapper has no [delete], so this frees the handle
	void IOpusDecoder.Close()
	{
		decoder.Dispose();
		Free();
	}

	sealed class Factory : IOpusDecoderStatic
	{
		IOpusDecoder IOpusDecoderStatic.Open( int sampleRate, int channels )
		{
			try
			{
#pragma warning disable CA2000 // the wrapper owns the decoder; Close disposes it
				return new OpusDecoder( new OpusVoiceDecoder( sampleRate, channels ) );
#pragma warning restore CA2000
			}
			catch ( ArgumentOutOfRangeException )
			{
				return null;
			}
		}
	}
}

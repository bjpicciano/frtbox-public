using System;
using System.Collections.Generic;
using Frtbox.Audio;
using Frtbox.Audio.Voice;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

// Voice chat's microphone and codec: mono float samples in, Opus frames between players, 16-bit samples out.
internal sealed unsafe class VoiceGlue : IVoiceGlueStatic
{
	sealed class Capture( IAudioCapture capture ) : NativeObject
	{
		public readonly IAudioCapture Device = capture;
		protected override void OnFree() => Device.Dispose();
	}

	sealed class Encoder( OpusVoiceEncoder encoder ) : NativeObject
	{
		public readonly OpusVoiceEncoder Opus = encoder;
		protected override void OnFree() => Opus.Dispose();
	}

	sealed class Decoder( OpusVoiceDecoder decoder ) : NativeObject
	{
		public readonly OpusVoiceDecoder Opus = decoder;
		protected override void OnFree() => Opus.Dispose();
	}

	// A process that plays through no device (a server, a test, the editor under automation) opens no microphone either
	static IReadOnlyList<AudioDeviceInfo> Devices()
	{
		if ( AudioDevice.Current is not SdlAudioOutput ) return [];
		try { return SoundSystem.Sdl.RecordingDevices(); }
		catch ( AudioDeviceException ) { return []; }
	}

	int IVoiceGlueStatic.GetRecordingDeviceCount() => Devices().Count;

	string IVoiceGlueStatic.GetRecordingDeviceName( int index )
	{
		var devices = Devices();
		return (uint)index < (uint)devices.Count ? devices[index].Id : null;
	}

	string IVoiceGlueStatic.GetDefaultRecordingDeviceName()
	{
		if ( AudioDevice.Current is not SdlAudioOutput ) return null;
		try { return SoundSystem.Sdl.DefaultRecordingDeviceName; }
		catch ( AudioDeviceException ) { return null; }
	}

	IntPtr IVoiceGlueStatic.OpenCapture( string deviceName, int sampleRate )
	{
		if ( AudioDevice.Current is not SdlAudioOutput ) return IntPtr.Zero;
		try
		{
#pragma warning disable CA2000 // the wrapper owns the capture; CloseCapture disposes it
			return SoundSystem.Sdl.OpenCapture( deviceName, sampleRate ) is { } capture ? new Capture( capture ).Handle : IntPtr.Zero;
#pragma warning restore CA2000
		}
		catch ( AudioDeviceException )
		{
			return IntPtr.Zero;
		}
	}

	void IVoiceGlueStatic.CloseCapture( IntPtr capture ) => Handles.Get<Capture>( capture )?.Free();

	int IVoiceGlueStatic.ReadCapture( IntPtr capture, IntPtr samples, int maxSamples )
	{
		if ( samples == IntPtr.Zero || maxSamples <= 0 || Handles.Get<Capture>( capture ) is not { } c ) return 0;
		return c.Device.Read( new Span<float>( (void*)samples, maxSamples ) );
	}

	IntPtr IVoiceGlueStatic.CreateEncoder( int sampleRate, int bitrate )
	{
		try
		{
#pragma warning disable CA2000 // the wrapper owns the encoder; DestroyEncoder disposes it
			return new Encoder( new OpusVoiceEncoder( sampleRate, bitrate ) ).Handle;
#pragma warning restore CA2000
		}
		catch ( ArgumentOutOfRangeException )
		{
			return IntPtr.Zero;
		}
	}

	void IVoiceGlueStatic.DestroyEncoder( IntPtr encoder ) => Handles.Get<Encoder>( encoder )?.Free();

	int IVoiceGlueStatic.Encode( IntPtr encoder, IntPtr samples, int frameSamples, IntPtr dest, int destCapacity )
	{
		if ( samples == IntPtr.Zero || dest == IntPtr.Zero || frameSamples <= 0 || destCapacity <= 0 || Handles.Get<Encoder>( encoder ) is not { } e ) return -1;
		return e.Opus.Encode( new ReadOnlySpan<float>( (void*)samples, frameSamples ), frameSamples, new Span<byte>( (void*)dest, destCapacity ) );
	}

	IntPtr IVoiceGlueStatic.CreateDecoder( int sampleRate )
	{
		try
		{
#pragma warning disable CA2000 // the wrapper owns the decoder; DestroyDecoder disposes it
			return new Decoder( new OpusVoiceDecoder( sampleRate ) ).Handle;
#pragma warning restore CA2000
		}
		catch ( ArgumentOutOfRangeException )
		{
			return IntPtr.Zero;
		}
	}

	void IVoiceGlueStatic.DestroyDecoder( IntPtr decoder ) => Handles.Get<Decoder>( decoder )?.Free();

	int IVoiceGlueStatic.Decode( IntPtr decoder, IntPtr data, int dataLength, IntPtr samples, int maxSamples )
	{
		if ( samples == IntPtr.Zero || maxSamples <= 0 || Handles.Get<Decoder>( decoder ) is not { } d ) return -1; // OPUS_BAD_ARG
		if ( data == IntPtr.Zero || dataLength <= 0 ) return -4; // OPUS_INVALID_PACKET
		return d.Opus.Decode( new ReadOnlySpan<byte>( (void*)data, dataLength ), new Span<short>( (void*)samples, maxSamples ), maxSamples );
	}
}

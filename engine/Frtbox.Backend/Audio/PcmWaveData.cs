using System;
using System.Runtime.InteropServices;
using Frtbox.Audio.Decoding;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed unsafe class PcmWaveData : Fields.CSimplePCMWaveData, ICSimplePCMWaveData
{
	IntPtr pcm;
	int size;

	void Decode( IntPtr data, int length, ContainerFormat expected, ContainerFormat alternative )
	{
		Release();
		if ( data == IntPtr.Zero || length <= 0 ) return;
		var bytes = new ReadOnlySpan<byte>( (void*)data, length ).ToArray();
		var format = AudioDecoders.Detect( bytes );
		if ( format != expected && format != alternative ) return;

		DecodedAudio audio;
		try
		{
			audio = AudioDecoders.DecodeAll( bytes );
		}
		catch ( Exception e ) when ( e is AudioFormatException or ArgumentException or InvalidOperationException )
		{
			return;
		}

		var samples = audio.Samples;
		if ( samples.Length == 0 ) return;
		size = samples.Length * sizeof( short );
		pcm = (IntPtr)NativeMemory.Alloc( (nuint)size );
		var dst = new Span<short>( (void*)pcm, samples.Length );
		for ( var i = 0; i < samples.Length; i++ )
			dst[i] = (short)Math.Clamp( (int)MathF.Round( (float.IsFinite( samples[i] ) ? samples[i] : 0) * 32767f ), short.MinValue, short.MaxValue );

		m_nFormat = 1; // WAVE_FORMAT_PCM
		m_nBits = 16;
		m_nChannels = (uint)audio.Channels;
		m_nSampleRate = (uint)audio.SampleRate;
		m_nSampleCount = (uint)audio.Frames;
		m_flDuration = (float)audio.Duration;
	}

	void Release()
	{
		if ( pcm != IntPtr.Zero ) NativeMemory.Free( (void*)pcm );
		pcm = IntPtr.Zero;
		size = 0;
	}

	protected override void OnFree()
	{
		Release();
		base.OnFree();
	}

	void ICSimplePCMWaveData.Dispose() { }

	void ICSimplePCMWaveData.ParseMP3File( IntPtr data, int length ) => Decode( data, length, ContainerFormat.Mp3, ContainerFormat.Mp3 );

	bool ICSimplePCMWaveData.ParseOGGFile( IntPtr data, int length )
	{
		Decode( data, length, ContainerFormat.OggVorbis, ContainerFormat.OggOpus );
		return size > 0;
	}

	unsafe byte[] ICSimplePCMWaveData.TakePCMData() => pcm == IntPtr.Zero || size <= 0 ? [] : new ReadOnlySpan<byte>( (void*)pcm, size ).ToArray();

	sealed class Factory : ICSimplePCMWaveDataStatic
	{
		ICSimplePCMWaveData ICSimplePCMWaveDataStatic.Create() => new PcmWaveData();
	}
}

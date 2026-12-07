using System;
using Frtbox.Audio;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed unsafe class AudioStream : NativeObject, ICAudioStreamManaged
{
	readonly AudioStreamSource stream;
	readonly SfxTable sfx;

	AudioStream( int channels, int sampleRate )
	{
		stream = new AudioStreamSource( "Sound Stream", channels, sampleRate );
		sfx = new SfxTable( stream.Source );
	}

	protected override string ManagedHandleType => "AudioStream";

	void ICAudioStreamManaged.Destroy()
	{
		stream.Destroy();
		Free();
	}

	void ICAudioStreamManaged.WriteAudioData( IntPtr data, uint frames, uint channels )
	{
		if ( data == IntPtr.Zero || frames == 0 || channels == 0 ) return;
		var count = (long)frames * channels;
		if ( count > int.MaxValue ) return;
		stream.Write( new ReadOnlySpan<short>( (void*)data, (int)count ), (int)channels );
	}

	uint ICAudioStreamManaged.QueuedSampleCount() => (uint)stream.QueuedFrames;
	uint ICAudioStreamManaged.MaxWriteSampleCount() => (uint)stream.MaxWriteFrames;
	uint ICAudioStreamManaged.LatencySamplesCount() => (uint)stream.LatencyFrames;
	void ICAudioStreamManaged.Pause() => stream.Pause();
	void ICAudioStreamManaged.Resume() => stream.Resume();
	void ICAudioStreamManaged.Close() => stream.Close();
	string ICAudioStreamManaged.GetName() => stream.Name;
	ICSfxTable ICAudioStreamManaged.GetSfxTable() => sfx;

	sealed class Factory : ICAudioStreamManagedStatic
	{
		ICAudioStreamManaged ICAudioStreamManagedStatic.Create( int channels, uint sampleRate )
		{
			if ( channels is < 1 or > 16 || sampleRate is < 1024 or > 384000 ) return null;
			return new AudioStream( channels, (int)sampleRate );
		}
	}
}

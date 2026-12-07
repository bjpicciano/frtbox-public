using System;
using System.Runtime.InteropServices;
using System.Threading;
using Frtbox.Audio;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed class SfxTable : NativeObject, ICSfxTable
{
	readonly Action<SoundSource> loader;
	Action<SoundSource> load;
	SoundSource source;

	public SfxTable( SoundSource source, Action<SoundSource> load = null )
	{
		this.source = source;
		Resource = new SoundResource( this );
		loader = this.load = load;
	}

	public void Reload()
	{
		if ( loader is null ) return;
		var fresh = SoundSource.CreatePending( source.Name );
		Volatile.Write( ref load, null );
		loader( fresh );
		Volatile.Write( ref source, fresh );
	}

	public void Preload()
	{
		var start = Interlocked.Exchange( ref load, null );
		if ( start is not null ) System.Threading.Tasks.Task.Run( () => start( Source ) );
	}

	public SoundSource Source => Volatile.Read( ref source );

	public SoundResource Resource { get; }

	// SoundFile.CacheStatus: NotLoaded, IsLoaded, ErrorLoading
	int ICSfxTable.GetCacheStatus() => Source.Status switch { SoundSourceStatus.Loaded => 1, SoundSourceStatus.Failed => 2, _ => 0 };

	int ICSfxTable.GetSampleCount() => Source.IsValidForPlayback ? (int)Math.Min( Source.Frames, int.MaxValue ) : 0;

	bool ICSfxTable.GetSamples( IntPtr samples, uint numSamples ) => CopySamples( samples, numSamples, false );

	bool ICSfxTable.GetSamplesInterleaved( IntPtr samples, uint numSamples ) => CopySamples( samples, numSamples, true );

	bool CopySamples( IntPtr destination, uint count, bool keepStereo )
	{
		Preload();
		var samples = Source.GetSamples16( keepStereo );
		if ( samples is null ) return false;
		if ( destination != IntPtr.Zero ) Marshal.Copy( samples, 0, destination, (int)Math.Min( count, (uint)samples.Length ) );
		return true;
	}

	IVSound_t ICSfxTable.GetSound() => Resource;

	bool ICSfxTable.IsValidForPlayback()
	{
		Preload();
		return Source.IsValidForPlayback;
	}

	bool ICSfxTable.FailedResourceLoad() => Source.FailedResourceLoad;

	ICAudioMixer ICSfxTable.CreateMixer()
	{
		Preload();
		var voice = Source.CreateVoice();
		return voice is null ? null : new AudioMixer( this, voice );
	}
}

internal sealed class SoundResource( SfxTable sfx ) : NativeResource, IVSound_t
{
	SoundSource source => sfx.Source;

	bool INativeResource.IsLoaded => source.IsValidForPlayback;

	bool INativeResource.IsError => source.FailedResourceLoad;

	Sandbox.SoundFormat IVSound_t.format() => (Sandbox.SoundFormat)source.Format;
	int IVSound_t.BitsPerSample() => source.BitsPerSample;
	int IVSound_t.channels() => source.Channels;
	int IVSound_t.BytesPerSample() => source.BytesPerSample;
	int IVSound_t.m_sampleFrameSize() => source.SampleFrameSize;

	// The managed SoundHandle times its start delay with the rate it reads when it's created, which can be before the file is read
	int IVSound_t.m_rate() => source.SampleRate > 0 ? source.SampleRate : MixFormat.SampleRate;

	float IVSound_t.Duration() => (float)source.Duration;
}

namespace Frtbox.Audio;

// Id is stable across runs: the device's name, with " (2)" and so on for duplicates. Empty means the system default.
public sealed record AudioDeviceInfo( string Id, string Name, bool IsDefault, bool IsAvailable );

public sealed record AudioOutputOptions
{
	// Null or empty for the system default, which follows the system when it changes.
	public string? DeviceId { get; init; }

	// Stays 2: the managed mixer's spatialisation (Steam Audio's binaural output and the fallback panner) produces stereo.
	public int Channels { get; init; } = 2;

	public double TargetLatencySeconds { get; init; } = 0.030;
}

// Write comes from the mixing thread; the control methods may come from any thread. Implementations lock internally and
// never call back into the mixer.
public interface IAudioOutputDevice : IDisposable
{
	string Name { get; }

	string DeviceId { get; }

	int ChannelCount { get; }

	int SampleRate => MixFormat.SampleRate;
	int BitsPerSample => 32;
	int BytesPerSample => 4;

	bool IsActive { get; }

	bool IsMuted { get; }

	// The engine starts audio on its first MuteDevice call.
	void Start();

	// Mixing carries on while muted, so time keeps moving.
	void SetMuted( bool muted );

	void Write( MixBufferSet buffers );

	int QueuedFrames { get; }

	int TargetLeadFrames { get; }

	int DeviceBufferFrames { get; }

	double LatencySeconds => (QueuedFrames + DeviceBufferFrames) / (double)MixFormat.SampleRate;

	// The engine asks for 0.5 s while loading stalls the mixer.
	void SetMixAhead( double seconds );

	void Clear();

	bool WaitForComplete( TimeSpan timeout );

	void SwitchDevice( string? deviceId );

	void Poll();

	WaitHandle DataRequested { get; }

	long FramesWritten { get; }

	long Underruns { get; }

	// Raised from the polling thread.
	event Action<IAudioOutputDevice>? DeviceChanged;

	string DebugInfo();
}

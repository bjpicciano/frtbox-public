using Frtbox.Audio.Native;

namespace Frtbox.Audio;

public interface IAudioCapture : IDisposable
{
	string DeviceName { get; }
	int SampleRate { get; }

	int Available { get; }

	int Read( Span<float> destination );
}

// Like the native glue, it never holds more than MaxBufferedSeconds, so a mic left unread doesn't deliver stale audio later.
// An unplugged device stays open but silent until its owner closes it on the device-removed event.
public sealed unsafe class SdlAudioCapture : IAudioCapture
{
	public const double MaxBufferedSeconds = 0.2;

	readonly Lock _lock = new();
	IntPtr _stream;
	float[] _discard = [];

	SdlAudioCapture( IntPtr stream, string name, int rate )
	{
		_stream = stream;
		DeviceName = name;
		SampleRate = rate;
	}

	internal static SdlAudioCapture? TryOpen( string? deviceId, int sampleRate )
	{
		if ( sampleRate is < 8000 or > 192000 ) return null;
		Sdl3Library.AcquireAudio( null );
		var device = SdlAudioSystem.Resolve( deviceId, recording: true );
		if ( device == 0 ) { Sdl3Library.ReleaseAudio(); return null; }

		var spec = new Sdl3.AudioSpec { Format = Sdl3.AudioF32, Channels = 1, Freq = sampleRate };
		var stream = Sdl3.OpenAudioDeviceStream( device, spec, null, IntPtr.Zero );
		if ( stream == IntPtr.Zero || !Sdl3.ResumeAudioStreamDevice( stream ) )
		{
			if ( stream != IntPtr.Zero ) Sdl3.DestroyAudioStream( stream );
			Sdl3Library.ReleaseAudio();
			return null;
		}
		var name = string.IsNullOrEmpty( deviceId ) ? Sdl3.GetAudioDeviceName( device ) : deviceId;
		return new SdlAudioCapture( stream, name, sampleRate );
	}

	public string DeviceName { get; }
	public int SampleRate { get; }

	public int Available
	{
		get
		{
			lock ( _lock ) return _stream == IntPtr.Zero ? 0 : Math.Max( 0, Sdl3.GetAudioStreamAvailable( _stream ) / sizeof( float ) );
		}
	}

	public int Read( Span<float> destination )
	{
		lock ( _lock )
		{
			if ( _stream == IntPtr.Zero || destination.IsEmpty ) return 0;
			var available = Sdl3.GetAudioStreamAvailable( _stream ) / sizeof( float );
			var keep = (int)(SampleRate * MaxBufferedSeconds);
			if ( available > keep )
			{
				var drop = available - keep;
				if ( _discard.Length < drop ) _discard = new float[drop];
				fixed ( float* d = _discard ) Sdl3.GetAudioStreamData( _stream, d, drop * sizeof( float ) );
			}
			fixed ( float* d = destination )
			{
				var bytes = Sdl3.GetAudioStreamData( _stream, d, destination.Length * sizeof( float ) );
				return Math.Max( 0, bytes / sizeof( float ) );
			}
		}
	}

	public void Dispose()
	{
		lock ( _lock )
		{
			if ( _stream == IntPtr.Zero ) return;
			Sdl3.DestroyAudioStream( _stream );
			_stream = IntPtr.Zero;
		}
		Sdl3Library.ReleaseAudio();
	}
}

public sealed class NullAudioCapture( int sampleRate ) : IAudioCapture
{
	public string DeviceName => "";
	public int SampleRate => sampleRate;
	public int Available => 0;
	public int Read( Span<float> destination ) => 0;
	public void Dispose() { }
}

using Frtbox.Audio.Decoding;
using Frtbox.Audio.Native;

namespace Frtbox.Audio;

// Device ids are names: SDL's numeric ids change between runs and the engine saves the chosen device in settings.
// Outputs and captures take their own references on SDL audio, so they outlive this safely.
public sealed class SdlAudioSystem : IDisposable
{
	bool _disposed;

	SdlAudioSystem() { }

	// The driver only applies when SDL audio isn't already running in the process.
	public static SdlAudioSystem Open( string? driver = null )
	{
		Sdl3Library.AcquireAudio( driver );
		return new SdlAudioSystem();
	}

	public string Driver => Sdl3.GetCurrentAudioDriver() ?? "";

	public IReadOnlyList<AudioDeviceInfo> PlaybackDevices() => List( recording: false );

	public IReadOnlyList<AudioDeviceInfo> RecordingDevices() => List( recording: true );

	public string DefaultPlaybackDeviceName => DefaultName( recording: false );

	public string DefaultRecordingDeviceName => DefaultName( recording: true );

	public SdlAudioOutput OpenOutput( AudioOutputOptions? options = null ) => new( options ?? new AudioOutputOptions() );

	public SdlAudioCapture? OpenCapture( string? deviceId, int sampleRate ) => SdlAudioCapture.TryOpen( deviceId, sampleRate );

	static readonly HashSet<Timer> _oneShots = new();

	// The stream closes itself when the sound is over.
	public unsafe bool PlayOneShot( ReadOnlyMemory<byte> file )
	{
		DecodedAudio audio;
		try
		{
			audio = AudioDecoders.DecodeAll( file );
		}
		catch ( AudioFormatException )
		{
			return false;
		}
		if ( audio.Frames == 0 || audio.Channels > MixFormat.MaxChannels ) return false;

		Sdl3Library.AcquireAudio( null );
		var spec = new Sdl3.AudioSpec { Format = Sdl3.AudioF32, Channels = audio.Channels, Freq = audio.SampleRate };
		var stream = Sdl3.OpenAudioDeviceStream( Sdl3.DefaultPlaybackDevice, spec, null, IntPtr.Zero );
		if ( stream == IntPtr.Zero )
		{
			Sdl3Library.ReleaseAudio();
			return false;
		}
		fixed ( float* data = audio.Samples ) Sdl3.PutAudioStreamData( stream, data, audio.Samples.Length * sizeof( float ) );
		Sdl3.ResumeAudioStreamDevice( stream );

		Timer? timer = null;
		timer = new Timer( _ =>
		{
			Sdl3.DestroyAudioStream( stream );
			Sdl3Library.ReleaseAudio();
			lock ( _oneShots ) _oneShots.Remove( timer! );
			timer!.Dispose();
		} );
		lock ( _oneShots ) _oneShots.Add( timer );
		timer.Change( TimeSpan.FromSeconds( audio.Duration + 0.5 ), Timeout.InfiniteTimeSpan );
		return true;
	}

	internal static IReadOnlyList<AudioDeviceInfo> List( bool recording )
	{
		var ids = Sdl3.GetDevices( recording );
		var defaultName = DefaultName( recording );
		var seen = new Dictionary<string, int>();
		var list = new List<AudioDeviceInfo>( ids.Length );
		foreach ( var id in ids )
		{
			var name = Sdl3.GetAudioDeviceName( id );
			var n = seen[name] = seen.GetValueOrDefault( name ) + 1;
			var unique = n == 1 ? name : $"{name} ({n})";
			list.Add( new AudioDeviceInfo( unique, name, name == defaultName && n == 1, true ) );
		}
		return list;
	}

	internal static uint Resolve( string? deviceId, bool recording )
	{
		if ( string.IsNullOrEmpty( deviceId ) ) return recording ? Sdl3.DefaultRecordingDevice : Sdl3.DefaultPlaybackDevice;
		var seen = new Dictionary<string, int>();
		foreach ( var id in Sdl3.GetDevices( recording ) )
		{
			var name = Sdl3.GetAudioDeviceName( id );
			var n = seen[name] = seen.GetValueOrDefault( name ) + 1;
			if ( (n == 1 ? name : $"{name} ({n})") == deviceId ) return id;
		}
		return 0;
	}

	// SDL names the physical device behind its default id on most backends; where it only reports a generic name, the first
	// listed device stands in, as SDL lists the default first.
	static string DefaultName( bool recording )
	{
		var ids = Sdl3.GetDevices( recording );
		if ( ids.Length == 0 ) return "";
		var name = Sdl3.GetAudioDeviceName( recording ? Sdl3.DefaultRecordingDevice : Sdl3.DefaultPlaybackDevice );
		foreach ( var id in ids )
			if ( Sdl3.GetAudioDeviceName( id ) == name ) return name;
		return Sdl3.GetAudioDeviceName( ids[0] );
	}

	public void Dispose()
	{
		if ( _disposed ) return;
		_disposed = true;
		Sdl3Library.ReleaseAudio();
	}
}

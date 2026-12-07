using System;
using System.Threading;
using Frtbox.Audio;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

// Tests and an automated editor mix to the null output, so nothing is ever audible from a test run.
internal sealed class AudioDevice : Ig_pAudioDeviceStatic, IBackendModule
{
	static readonly object sync = new();
	static bool chosen;
	static IAudioOutputDevice device;
	static AudioMixPump pump;
	static bool shutDown;

	internal static IAudioOutputDevice Current
	{
		get
		{
			if ( Volatile.Read( ref chosen ) ) return device;
			lock ( sync )
			{
				if ( !chosen )
				{
					device = Choose();
					Volatile.Write( ref chosen, true );
				}
				return device;
			}
		}
	}

	void IBackendModule.Initialize()
	{
		AudioDiagnostics.Warning += message => Runtime.Log( $"audio: {message}" );
		Core.Engine.ShuttingDown += Shutdown;
	}

	static IAudioOutputDevice Choose()
	{
		var mode = Runtime.Mode;
		var setting = mode.HasFlag( HostMode.Test ) ? "null"
			: !mode.HasFlag( HostMode.Client ) && !mode.HasFlag( HostMode.Editor ) ? "none"
			: Environment.GetEnvironmentVariable( "FRTBOX_EDITOR_AUTOMATION" ) == "1" ? "null"
			: "sdl";
		var requested = Environment.GetEnvironmentVariable( "FRTBOX_AUDIO_DEVICE" )?.Trim().ToLowerInvariant();
		if ( requested is "sdl" or "none" || (requested is "null" && setting != "none") ) setting = requested;

		switch ( setting )
		{
			case "none":
				return null;
			case "sdl":
				try
				{
					return SoundSystem.Sdl.OpenOutput();
				}
				catch ( Exception e ) when ( e is AudioDeviceException or DllNotFoundException or EntryPointNotFoundException )
				{
					Runtime.Log( $"audio: no output device ({e.Message}); mixing to nothing" );
					return new NullAudioOutput();
				}
			default:
				return new NullAudioOutput();
		}
	}

	static void Start( IAudioOutputDevice output )
	{
		if ( pump is not null || shutDown ) return;
		lock ( sync )
		{
			if ( pump is not null || shutDown ) return;
			var p = new AudioMixPump( output, ManagedCall.MixingThread.MixOneBuffer );
			p.Error += e => Runtime.Log( $"audio: mixing failed: {e}" );
			p.Start();
			pump = p;
		}
	}

	static void Shutdown()
	{
		IAudioOutputDevice output;
		AudioMixPump p;
		lock ( sync )
		{
			shutDown = true;
			output = device;
			p = pump;
			pump = null;
		}

		if ( !AudioRuntime.Shutdown( p, TimeSpan.FromSeconds( 2 ) ) )
			Runtime.Log( "audio: a mixing or decoding thread was still busy at shutdown" );
		output?.Dispose();
	}

	bool Ig_pAudioDeviceStatic.IsValid() => Current is not null;

	string Ig_pAudioDeviceStatic.Name() => Current?.Name ?? "";
	uint Ig_pAudioDeviceStatic.ChannelCount() => (uint)(Current?.ChannelCount ?? 2);
	uint Ig_pAudioDeviceStatic.MixChannelCount() => (uint)(Current?.ChannelCount ?? 2);
	uint Ig_pAudioDeviceStatic.BitsPerSample() => (uint)(Current?.BitsPerSample ?? 32);
	uint Ig_pAudioDeviceStatic.BytesPerSample() => (uint)(Current?.BytesPerSample ?? 4);
	uint Ig_pAudioDeviceStatic.SampleRate() => (uint)(Current?.SampleRate ?? MixFormat.SampleRate);
	bool Ig_pAudioDeviceStatic.IsActive() => Current?.IsActive ?? false;

	void Ig_pAudioDeviceStatic.CancelOutput() => Current?.Clear();
	void Ig_pAudioDeviceStatic.ClearBuffer() => Current?.Clear();
	void Ig_pAudioDeviceStatic.WaitForComplete() => Current?.WaitForComplete( TimeSpan.FromSeconds( 2 ) );
	void Ig_pAudioDeviceStatic.SetMixAhead( float seconds ) => Current?.SetMixAhead( seconds );
	void Ig_pAudioDeviceStatic.OutputDebugInfo() => Runtime.Diagnostic( $"audio: {Current?.DebugInfo() ?? "no output device"}" );

	void Ig_pAudioDeviceStatic.MuteDevice( bool mute )
	{
		var output = Current;
		if ( output is null ) return;
		Start( output );
		if ( output.IsMuted != mute ) output.SetMuted( mute );
	}

	void Ig_pAudioDeviceStatic.SendOutput( ICAudioMixDeviceBuffers buffers )
	{
		var set = MixDeviceBuffers.Of( buffers );
		if ( set is not null ) Current?.Write( set );
	}
}

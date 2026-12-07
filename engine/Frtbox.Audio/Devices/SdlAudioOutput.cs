using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Frtbox.Audio.Native;

namespace Frtbox.Audio;

// SDL's pull callback only signals DataRequested and never mixes: mixing from SDL's thread would take the managed mixer's
// lock while SDL holds the stream's, the reverse of the order Write takes them in.
public sealed unsafe class SdlAudioOutput : IAudioOutputDevice
{
	const double PollInterval = 1.0;

	internal static volatile bool SimulateOpenFailure;

	readonly Lock _lock = new();
	readonly AutoResetEvent _requested = new( false );
	readonly double _targetLatency;
	readonly Stopwatch _outageClock = new();
	GCHandle _self;
	IntPtr _stream;
	string _requestedId;
	bool _onFallback;
	bool _retry;
	long _outageWritten;
	float[] _interleaved;
	ChannelConverter? _converter;
	float[] _converted = [];
	double _mixAhead;
	long _framesWritten;
	long _underruns;
	long _lastPoll;
	bool _started;
	bool _muted;
	bool _disposed;

	internal SdlAudioOutput( AudioOutputOptions options )
	{
		if ( options.Channels is < 1 or > MixFormat.MaxChannels ) throw new ArgumentOutOfRangeException( nameof( options ) );
		Sdl3Library.AcquireAudio( null );
		ChannelCount = options.Channels;
		_targetLatency = Math.Max( 0, options.TargetLatencySeconds );
		_requestedId = options.DeviceId ?? "";
		_interleaved = new float[MixFormat.BufferFrames * ChannelCount];
		_self = GCHandle.Alloc( this, GCHandleType.Weak );
		try
		{
			var device = SdlAudioSystem.Resolve( _requestedId, recording: false );
			if ( device == 0 ) throw new AudioDeviceException( $"No playback device named \"{_requestedId}\"" );
			var stream = TryOpen( device );
			if ( stream == IntPtr.Zero ) throw new AudioDeviceException( $"SDL couldn't open playback: {Sdl3.GetError()}" );
			Install( stream, device );
		}
		catch
		{
			_self.Free();
			Sdl3Library.ReleaseAudio();
			throw;
		}
	}

	public string Name { get; private set; } = "";
	public string DeviceId => _requestedId;
	public int ChannelCount { get; }
	public bool IsActive => _started && !_disposed;
	public bool IsMuted => _muted;
	public WaitHandle DataRequested => _requested;
	public long FramesWritten => Interlocked.Read( ref _framesWritten );
	public long Underruns => Interlocked.Read( ref _underruns );

	public bool IsOnFallback => _onFallback;

	public bool IsInOutage { get { lock ( _lock ) return _stream == IntPtr.Zero; } }

	public string Driver => Sdl3.GetCurrentAudioDriver() ?? "";

	public event Action<IAudioOutputDevice>? DeviceChanged;

	public int QueuedFrames
	{
		get
		{
			lock ( _lock )
			{
				if ( _stream != IntPtr.Zero ) return Sdl3.GetAudioStreamQueued( _stream ) / (sizeof( float ) * ChannelCount);
				return (int)Math.Max( 0, _outageWritten - OutageDue() );
			}
		}
	}

	// Under the lock.
	long OutageDue() => (long)(_outageClock.Elapsed.TotalSeconds * MixFormat.SampleRate);

	public double LatencySeconds => (QueuedFrames + DeviceBufferFrames) / (double)MixFormat.SampleRate;

	public int TargetLeadFrames => (int)((_targetLatency + Volatile.Read( ref _mixAhead )) * MixFormat.SampleRate) + MixFormat.BufferFrames;

	public int DeviceBufferFrames
	{
		get
		{
			lock ( _lock )
			{
				if ( _stream == IntPtr.Zero ) return 0;
				var device = Sdl3.GetAudioStreamDevice( _stream );
				if ( !Sdl3.GetAudioDeviceFormat( device, out var spec, out var frames ) || spec.Freq <= 0 ) return 0;
				return (int)((long)frames * MixFormat.SampleRate / spec.Freq);
			}
		}
	}

	IntPtr TryOpen( uint device )
	{
		if ( SimulateOpenFailure ) return IntPtr.Zero;
		var spec = new Sdl3.AudioSpec { Format = Sdl3.AudioF32, Channels = ChannelCount, Freq = MixFormat.SampleRate };
		var stream = Sdl3.OpenAudioDeviceStream( device, spec, &OnStreamRequest, GCHandle.ToIntPtr( _self ) );
		if ( stream == IntPtr.Zero ) return IntPtr.Zero;
		Sdl3.SetAudioStreamGain( stream, _muted ? 0 : 1 );
		if ( _started ) Sdl3.ResumeAudioStreamDevice( stream );
		return stream;
	}

	// Under the lock (or in the constructor).
	void Install( IntPtr stream, uint device )
	{
		var old = _stream;
		_stream = stream;
		_retry = false;
		_outageClock.Reset();
		_outageWritten = 0;
		Name = device == Sdl3.DefaultPlaybackDevice ? DefaultName() : Sdl3.GetAudioDeviceName( device );
		if ( old != IntPtr.Zero ) Sdl3.DestroyAudioStream( old );
	}

	static string DefaultName()
	{
		var list = SdlAudioSystem.List( recording: false );
		return list.FirstOrDefault( d => d.IsDefault )?.Name ?? Sdl3.GetAudioDeviceName( Sdl3.DefaultPlaybackDevice );
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void OnStreamRequest( IntPtr userdata, IntPtr stream, int additional, int total )
	{
		// SDL's device thread, with the stream locked: signal and return.
		if ( GCHandle.FromIntPtr( userdata ).Target is not SdlAudioOutput self ) return;
		if ( additional > 0 && self._started && Interlocked.Read( ref self._framesWritten ) > 0 ) Interlocked.Increment( ref self._underruns );
		self._requested.Set();
	}

	public void Start()
	{
		lock ( _lock )
		{
			ObjectDisposedException.ThrowIf( _disposed, this );
			if ( _started ) return;
			_started = true;
			if ( _stream != IntPtr.Zero && !Sdl3.ResumeAudioStreamDevice( _stream ) )
				AudioDiagnostics.Report( $"SDL couldn't start playback: {Sdl3.GetError()}" );
		}
	}

	public void SetMuted( bool muted )
	{
		lock ( _lock )
		{
			_muted = muted;
			if ( _stream != IntPtr.Zero ) Sdl3.SetAudioStreamGain( _stream, muted ? 0 : 1 );
		}
	}

	public void Write( MixBufferSet buffers )
	{
		const int frames = MixFormat.BufferFrames;
		lock ( _lock )
		{
			if ( _disposed ) return;
			if ( _stream == IntPtr.Zero )
			{
				// No device: the buffer is played to nobody, at the rate a device would take it.
				_outageWritten = Math.Max( _outageWritten, OutageDue() ) + frames;
			}
			else
			{
				Interleave( buffers, frames );
				fixed ( float* data = _interleaved ) Sdl3.PutAudioStreamData( _stream, data, frames * ChannelCount * sizeof( float ) );
			}
		}
		Interlocked.Add( ref _framesWritten, frames );
	}

	void Interleave( MixBufferSet buffers, int frames )
	{
		var have = buffers.ChannelCount;
		if ( have == ChannelCount )
		{
			for ( var c = 0; c < ChannelCount; c++ )
			{
				var src = buffers.Channel( c );
				for ( var i = 0; i < frames; i++ ) _interleaved[i * ChannelCount + c] = src[i];
			}
			return;
		}

		if ( _converter is null || _converter.Inputs != have ) _converter = new ChannelConverter( have, ChannelCount );
		if ( _converted.Length < frames * have ) _converted = new float[frames * have];
		for ( var c = 0; c < have; c++ )
		{
			var src = buffers.Channel( c );
			for ( var i = 0; i < frames; i++ ) _converted[i * have + c] = src[i];
		}
		_converter.Convert( _converted, _interleaved, frames );
	}

	public void SetMixAhead( double seconds ) => Volatile.Write( ref _mixAhead, Math.Max( 0, seconds ) );

	public void Clear()
	{
		lock ( _lock )
		{
			if ( _stream != IntPtr.Zero ) Sdl3.ClearAudioStream( _stream );
			else _outageWritten = OutageDue();
		}
	}

	public bool WaitForComplete( TimeSpan timeout )
	{
		var sw = Stopwatch.StartNew();
		while ( QueuedFrames > 0 )
		{
			if ( sw.Elapsed > timeout || !IsActive ) return false;
			_requested.WaitOne( 5 );
		}
		return true;
	}

	public void SwitchDevice( string? deviceId )
	{
		lock ( _lock ) _requestedId = deviceId ?? "";
		if ( Reopen() ) DeviceChanged?.Invoke( this );
	}

	public void Poll()
	{
		var now = Stopwatch.GetTimestamp();
		if ( Stopwatch.GetElapsedTime( Interlocked.Read( ref _lastPoll ), now ).TotalSeconds < PollInterval ) return;
		Interlocked.Exchange( ref _lastPoll, now );

		bool needed;
		lock ( _lock )
		{
			if ( _disposed ) return;
			needed = _retry || _stream == IntPtr.Zero;
			if ( !needed && !string.IsNullOrEmpty( _requestedId ) )
			{
				var present = SdlAudioSystem.Resolve( _requestedId, recording: false ) != 0;
				needed = present == _onFallback;
			}
		}
		if ( needed && Reopen() ) DeviceChanged?.Invoke( this );
	}

	// The device is opened outside the lock, as it can take a while.
	bool Reopen()
	{
		string requested;
		lock ( _lock )
		{
			if ( _disposed ) return false;
			requested = _requestedId;
		}

		var device = SdlAudioSystem.Resolve( requested, recording: false );
		var fallback = device == 0;
		if ( fallback ) device = Sdl3.DefaultPlaybackDevice;
		var stream = TryOpen( device );

		lock ( _lock )
		{
			if ( _disposed || stream == IntPtr.Zero )
			{
				if ( stream != IntPtr.Zero ) Sdl3.DestroyAudioStream( stream );
				if ( !_disposed && !_retry )
				{
					AudioDiagnostics.Report( $"Couldn't open audio device \"{(fallback ? "default" : requested)}\": {Sdl3.GetError()}; retrying" );
					// Without any stream, time still has to pass for the mixer.
					if ( _stream == IntPtr.Zero ) _outageClock.Restart();
				}
				_retry = true;
				return false;
			}
			_onFallback = fallback;
			Install( stream, device );
			return true;
		}
	}

	internal void DropStreamForTest()
	{
		lock ( _lock )
		{
			if ( _stream != IntPtr.Zero ) Sdl3.DestroyAudioStream( _stream );
			_stream = IntPtr.Zero;
			_retry = true;
			_outageClock.Restart();
			_outageWritten = 0;
		}
	}

	public string DebugInfo()
	{
		lock ( _lock )
		{
			var info = $"SDL {Sdl3Library.LoadedVersion} driver {Driver}, \"{Name}\"{(_onFallback ? " (fallback)" : "")}{(_stream == IntPtr.Zero ? " (no device, retrying)" : "")}, {ChannelCount}ch float {MixFormat.SampleRate} Hz";
			if ( _stream != IntPtr.Zero && Sdl3.GetAudioDeviceFormat( Sdl3.GetAudioStreamDevice( _stream ), out var spec, out var frames ) )
				info += $", hardware {spec.Channels}ch {spec.Freq} Hz buffer {frames} frames";
			var queued = _stream == IntPtr.Zero ? Math.Max( 0, _outageWritten - OutageDue() ) : Sdl3.GetAudioStreamQueued( _stream ) / (4 * ChannelCount);
			return info + $", queued {queued} frames, written {FramesWritten}, underruns {Underruns}{(_muted ? ", muted" : "")}";
		}
	}

	public void Dispose()
	{
		lock ( _lock )
		{
			if ( _disposed ) return;
			_disposed = true;
			if ( _stream != IntPtr.Zero ) Sdl3.DestroyAudioStream( _stream );
			_stream = IntPtr.Zero;
		}
		// Destroying the stream waited out any callback in flight, so the handle can go.
		_self.Free();
		_requested.Set();
		_requested.Dispose();
		Sdl3Library.ReleaseAudio();
	}
}

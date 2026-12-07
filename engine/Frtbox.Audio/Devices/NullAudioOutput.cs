using System.Diagnostics;

namespace Frtbox.Audio;

// Consumes what's written at real time, so a mixer pumping it runs at the same pace it would on a device.
public sealed class NullAudioOutput : IAudioOutputDevice
{
	readonly Lock _lock = new();
	readonly AutoResetEvent _requested = new( false );
	readonly Stopwatch _clock = new();
	readonly bool _manualClock;
	readonly double _targetLatency;
	readonly Timer? _ticker;
	long _consumed;
	long _written;
	double _mixAhead;
	bool _disposed;

	public NullAudioOutput( int channels = 2, bool manualClock = false, double targetLatencySeconds = 0.030 )
	{
		if ( channels is < 1 or > MixFormat.MaxChannels ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		ChannelCount = channels;
		_manualClock = manualClock;
		_targetLatency = targetLatencySeconds;
		// Wake a feeder about as often as a device would pull.
		if ( !manualClock ) _ticker = new Timer( _ => Signal(), null, Timeout.Infinite, Timeout.Infinite );
	}

	// The set is only valid during the call.
	public Action<MixBufferSet>? Sink { get; set; }

	public string Name => "Null Output";
	public string DeviceId => "";
	public int ChannelCount { get; }
	public bool IsActive { get; private set; }
	public bool IsMuted { get; private set; }
	public WaitHandle DataRequested => _requested;
	public long FramesWritten => Interlocked.Read( ref _written );
	public long Underruns { get; private set; }
	public int DeviceBufferFrames => 0;
	public double LatencySeconds => (QueuedFrames + DeviceBufferFrames) / (double)MixFormat.SampleRate;

	public int TargetLeadFrames => (int)((_targetLatency + Volatile.Read( ref _mixAhead )) * MixFormat.SampleRate) + MixFormat.BufferFrames;

	public event Action<IAudioOutputDevice>? DeviceChanged { add { } remove { } }

	public int QueuedFrames
	{
		get
		{
			lock ( _lock )
			{
				Consume();
				return (int)(_written - _consumed);
			}
		}
	}

	void Consume()
	{
		if ( !IsActive || _manualClock ) return;
		var due = _clockBase + (long)(_clock.Elapsed.TotalSeconds * MixFormat.SampleRate);
		if ( due >= _written )
		{
			// Starved: the time without data is gone, as on a device.
			if ( !_starved && _written > 0 ) Underruns++;
			_starved = true;
			_clockBase = _written;
			_clock.Restart();
			_consumed = _written;
			return;
		}
		_consumed = Math.Max( _consumed, due );
	}

	long _clockBase;
	bool _starved;

	public void Advance( int frames )
	{
		lock ( _lock )
		{
			_consumed = Math.Min( _written, _consumed + frames );
		}
		Signal();
	}

	void Signal()
	{
		try
		{
			if ( !_disposed ) _requested.Set();
		}
		catch ( ObjectDisposedException )
		{
		}
	}

	public void Start()
	{
		lock ( _lock )
		{
			if ( IsActive ) return;
			IsActive = true;
			_clock.Restart();
			_clockBase = _written;
			_ticker?.Change( 5, 5 );
		}
	}

	public void SetMuted( bool muted ) => IsMuted = muted;

	public void Write( MixBufferSet buffers )
	{
		Sink?.Invoke( buffers );
		lock ( _lock )
		{
			Consume();
			_written += MixFormat.BufferFrames;
			_starved = false;
		}
	}

	public void SetMixAhead( double seconds ) => Volatile.Write( ref _mixAhead, Math.Max( 0, seconds ) );

	public void Clear()
	{
		lock ( _lock ) _consumed = _written;
	}

	public bool WaitForComplete( TimeSpan timeout )
	{
		var sw = Stopwatch.StartNew();
		while ( QueuedFrames > 0 )
		{
			if ( sw.Elapsed > timeout || (_manualClock && !IsActive) ) return false;
			Thread.Sleep( 1 );
		}
		return true;
	}

	public void SwitchDevice( string? deviceId ) { }
	public void Poll() { }

	public string DebugInfo() => $"Null output, {ChannelCount}ch float {MixFormat.SampleRate} Hz, queued {QueuedFrames} frames, written {FramesWritten}{(IsMuted ? ", muted" : "")}";

	public void Dispose()
	{
		lock ( _lock )
		{
			if ( _disposed ) return;
			_disposed = true;
			IsActive = false;
		}
		_ticker?.Dispose();
		_requested.Set();
		_requested.Dispose();
	}
}

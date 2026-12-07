namespace Frtbox.Audio;

// Every mix happens on this one thread, which is what the managed mixer's snapshot hand-off assumes.
public sealed class AudioMixPump : IDisposable
{
	readonly IAudioOutputDevice _device;
	readonly Action _mixOneBuffer;
	readonly Thread _thread;
	volatile bool _stop;
	long _buffersMixed;

	public AudioMixPump( IAudioOutputDevice device, Action mixOneBuffer, string threadName = "Frtbox Audio Mix" )
	{
		_device = device;
		_mixOneBuffer = mixOneBuffer;
		_thread = new Thread( Run ) { Name = threadName, IsBackground = true, Priority = ThreadPriority.AboveNormal };
	}

	public event Action<Exception>? Error;

	public long BuffersMixed => Interlocked.Read( ref _buffersMixed );

	public Thread Thread => _thread;

	public bool IsRunning => _thread.IsAlive && !_stop;

	public void Start()
	{
		_device.Start();
		_thread.Start();
	}

	void Run()
	{
		MixThread.Enter();
		var wait = Math.Max( 1, (int)(MixFormat.BufferSeconds * 1000 / 2) );
		while ( !_stop )
		{
			try
			{
				_device.Poll();
				var guard = 0;
				while ( !_stop && _device.QueuedFrames < _device.TargetLeadFrames && guard++ < 128 )
				{
					var before = _device.FramesWritten;
					try
					{
						_mixOneBuffer();
					}
					catch ( Exception e )
					{
						Report( e );
					}
					Interlocked.Increment( ref _buffersMixed );
					if ( _device.FramesWritten == before ) break;
				}
				_device.DataRequested.WaitOne( wait );
			}
			catch ( ObjectDisposedException )
			{
				return;
			}
			catch ( Exception e )
			{
				// The device itself failed: report it and keep going rather than take the process down.
				Report( e );
				Thread.Sleep( wait );
			}
		}
	}

	void Report( Exception e )
	{
		try
		{
			Error?.Invoke( e );
		}
		catch ( Exception )
		{
		}
	}

	// Call before disposing the device.
	public bool Stop( TimeSpan timeout )
	{
		_stop = true;
		if ( !_thread.IsAlive ) return true;
		return _thread.Join( timeout );
	}

	public void Dispose() => Stop( TimeSpan.FromSeconds( 2 ) );
}

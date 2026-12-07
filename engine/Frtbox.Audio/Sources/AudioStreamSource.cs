namespace Frtbox.Audio;

// Each voice has its own read position, so playing a stream twice plays it twice: SoundStream's API implies one queue whose
// length counts from the slowest voice. The queue grows to hold whatever is written, as speech synthesis writes a whole
// utterance before playing it; MaxWriteFrames is advisory.
public sealed class AudioStreamSource
{
	readonly Lock _lock = new();
	readonly List<Cursor> _readers = new();
	short[] _ring;          // frames [_base, _written), interleaved, starting at ring frame _base % capacity
	long _base;
	long _written;
	ChannelConverter? _converter;
	float[] _convertIn = [];
	float[] _convertOut = [];
	short[] _converted = [];

	public int NominalCapacityFrames { get; }

	public const double LagLimitSeconds = 5;

	public const double QueueLimitSeconds = 120;

	public AudioStreamSource( string name, int channels, int sampleRate )
	{
		if ( channels is < 1 or > 16 ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		if ( sampleRate < 1024 ) throw new ArgumentOutOfRangeException( nameof( sampleRate ) );
		Name = name;
		RequestedChannels = channels;
		// The mixer takes at most 8 channels a voice: wider streams are folded to stereo as they're written.
		Channels = channels > MixFormat.MaxChannels ? 2 : channels;
		SampleRate = sampleRate;
		NominalCapacityFrames = sampleRate * 2;
		_ring = new short[NominalCapacityFrames * Channels];
		Source = SoundSource.ForStream( this );
	}

	public string Name { get; }
	public int RequestedChannels { get; }
	public int Channels { get; }
	public int SampleRate { get; }

	public SoundSource Source { get; }

	public bool IsPaused { get; private set; }
	public bool IsClosed { get; private set; }

	public bool IsDestroyed { get; private set; }

	public int QueuedFrames { get { lock ( _lock ) return (int)(_written - Oldest()); } }

	public int MaxWriteFrames { get { lock ( _lock ) return Math.Max( 0, NominalCapacityFrames - (int)(_written - Oldest()) ); } }

	public int LatencyFrames => QueuedFrames + MixFormat.BufferFrames;

	public void Pause() => IsPaused = true;
	public void Resume() => IsPaused = false;

	public void Close() => IsClosed = true;

	// Voices still playing it finish what's queued and end rather than wait for more.
	public void Destroy()
	{
		lock ( _lock )
		{
			IsDestroyed = true;
			IsClosed = true;
		}
	}

	long Oldest()
	{
		if ( _readers.Count == 0 ) return _base;
		var min = long.MaxValue;
		foreach ( var r in _readers ) min = Math.Min( min, r.At );
		return min;
	}

	// WriteAudioData's count is frames.
	public void Write( ReadOnlySpan<short> samples, int channels )
	{
		if ( channels < 1 ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		var frames = samples.Length / channels;
		if ( frames == 0 ) return;

		lock ( _lock )
		{
			if ( IsDestroyed ) return;
			if ( channels == Channels )
			{
				Push( samples[..(frames * Channels)] );
				return;
			}

			if ( _converter is null || _converter.Inputs != channels ) _converter = new ChannelConverter( channels, Channels );
			if ( _convertIn.Length < frames * channels ) _convertIn = new float[frames * channels];
			if ( _convertOut.Length < frames * Channels ) _convertOut = new float[frames * Channels];
			if ( _converted.Length < frames * Channels ) _converted = new short[frames * Channels];
			for ( var i = 0; i < frames * channels; i++ ) _convertIn[i] = samples[i] * (1f / 32768);
			_converter.Convert( _convertIn, _convertOut, frames );
			for ( var i = 0; i < frames * Channels; i++ ) _converted[i] = PcmData.ToInt16( _convertOut[i] );
			Push( _converted.AsSpan( 0, frames * Channels ) );
		}
	}

	// Under the lock.
	void LimitLag()
	{
		if ( _readers.Count == 0 ) return;
		var fastest = long.MinValue;
		foreach ( var r in _readers ) fastest = Math.Max( fastest, r.At );
		var floor = Math.Max( fastest - (long)(LagLimitSeconds * SampleRate), _written - (long)(QueueLimitSeconds * SampleRate) );
		foreach ( var r in _readers )
		{
			if ( r.At >= floor ) continue;
			if ( !r.Warned ) AudioDiagnostics.Report( $"A voice of stream \"{Name}\" fell {(floor - r.At) / (double)SampleRate:F1} s behind and skipped ahead" );
			r.Warned = true;
			r.At = floor;
		}
		_base = Math.Max( _base, Oldest() );
	}

	// Under the lock.
	void Push( ReadOnlySpan<short> samples )
	{
		LimitLag();
		var frames = samples.Length / Channels;
		var capacity = _ring.Length / Channels;
		var held = (int)(_written - _base);
		if ( held + frames > capacity )
		{
			var grown = Math.Max( capacity * 2, held + frames );
			var ring = new short[grown * Channels];
			for ( var f = _base; f < _written; f++ )
				_ring.AsSpan( (int)(f % capacity) * Channels, Channels ).CopyTo( ring.AsSpan( (int)(f % grown) * Channels ) );
			_ring = ring;
			capacity = grown;
		}

		var at = (int)(_written % capacity);
		var first = Math.Min( frames, capacity - at );
		samples[..(first * Channels)].CopyTo( _ring.AsSpan( at * Channels ) );
		samples[(first * Channels)..].CopyTo( _ring );
		_written += frames;
		LimitLag();
	}

	int Read( Cursor cursor, Span<float> destination )
	{
		lock ( _lock )
		{
			var frames = (int)Math.Min( destination.Length / Channels, _written - cursor.At );
			if ( frames <= 0 ) return 0;
			var capacity = _ring.Length / Channels;
			for ( var f = 0; f < frames; f++ )
			{
				var src = (int)((cursor.At + f) % capacity) * Channels;
				for ( var c = 0; c < Channels; c++ ) destination[f * Channels + c] = _ring[src + c] * (1f / 32768);
			}
			cursor.At += frames;
			_base = Oldest();
			return frames;
		}
	}

	internal ISampleCursor OpenCursor()
	{
		lock ( _lock )
		{
			var cursor = new Cursor( this, Oldest() );
			_readers.Add( cursor );
			return cursor;
		}
	}

	void Close( Cursor cursor )
	{
		lock ( _lock )
		{
			_readers.Remove( cursor );
			_base = Math.Max( _base, Oldest() );
		}
	}

	sealed class Cursor( AudioStreamSource stream, long at ) : ISampleCursor
	{
		public long At = at;
		public bool Warned;

		public long Position { get { lock ( stream._lock ) return At; } }
		public bool EndOfData { get { lock ( stream._lock ) return stream.IsClosed && At >= stream._written; } }
		public bool RandomAccess => false;
		public void Seek( long frame ) { }
		public int Read( Span<float> destination ) => stream.Read( this, destination );
		public void Dispose() => stream.Close( this );
	}
}

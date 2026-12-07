using System.Buffers;
using System.Diagnostics;
using Frtbox.Audio.Decoding;

namespace Frtbox.Audio;

// The mixing thread only copies out of the ring: no decoding, no allocation, no waiting, one short lock that no decode
// holds. The decoder belongs to whichever thread takes it (an atomic flag, never a lock), so nothing waits for a decode.
internal sealed class StreamingCursor : ISampleCursor
{
	internal const int Chunk = 2048;

	// One mix buffer at twice the mix rate, plus the kernel's reach.
	const int PrimeFrames = 1100;

	// Half a second at 96 kHz.
	internal const int MaxRingFrames = 48000;

	// Loop wraps tracked at once; tiny loops wait for room.
	const int MaxSegments = 32;

	// Decoder ownership: Free, Busy (one thread is decoding), or Released (disposed, by whoever found it free last).
	const int Free = 0, Busy = 1, Released = 2;
	int _owner;

	readonly Lock _lock = new();  // held only to copy frames or update counters, never while decoding
	readonly IAudioDecoder _decoder;
	readonly bool _boundedSeek;
	readonly int _channels;
	readonly float[] _ring;
	readonly int _capacity;
	readonly float[] _chunk;

	// Ring contents, under _lock: frames [_head, _head + _count) mod capacity, split into segments of contiguous source frames.
	int _head;
	int _count;
	readonly (long Start, int Frames)[] _segments = new (long, int)[MaxSegments];
	int _segHead;
	int _segCount;
	long _position;

	long _decodeAt;
	long _pendingSeek = -1;
	bool _seekPending;
	int _generation;
	long _loopStart = -1, _loopEnd = -1;
	bool _ended;
	bool _failed;
	volatile bool _disposed;

	public StreamingCursor( PreparedAudio prepared )
	{
		_channels = prepared.Channels;
		if ( _channels is < 1 or > MixFormat.MaxChannels ) throw new AudioFormatException( $"{_channels} channels can't stream" );
		// Half a second at the source's rate, but never more than MaxRingFrames whatever a header claims. Rented, so
		// voices coming and going don't churn the large object heap; they go back when the cursor is disposed.
		_capacity = Math.Clamp( prepared.SampleRate / 2, 4 * Chunk, MaxRingFrames );
		_ring = ArrayPool<float>.Shared.Rent( _capacity * _channels );
		_chunk = ArrayPool<float>.Shared.Rent( Chunk * _channels );
		_boundedSeek = prepared.SeeksInBoundedWork;
		_decoder = AudioDecoders.Open( prepared );
		// The first mix buffer's worth now, on the caller's thread, so the voice starts at once; the worker does the rest.
		Work( PrimeFrames );
		StreamingService.Register( this );
	}

	public long Position
	{
		get { lock ( _lock ) return _position; }
	}

	public bool EndOfData
	{
		get { lock ( _lock ) return _count == 0 && !_seekPending && (_ended || _failed); }
	}

	public bool Failed
	{
		get { lock ( _lock ) return _failed; }
	}

	public bool RandomAccess => false;

	public bool SeekPending
	{
		get { lock ( _lock ) return _seekPending && !_failed; }
	}

	internal bool Starved
	{
		get { lock ( _lock ) return _count == 0 && !_ended && !_failed; }
	}

	public int Read( Span<float> destination )
	{
		int got;
		lock ( _lock )
		{
			if ( _segCount == 0 || _disposed ) return 0;
			var seg = _segments[_segHead];
			got = Math.Min( destination.Length / _channels, seg.Frames );
			var first = Math.Min( got, _capacity - _head );
			_ring.AsSpan( _head * _channels, first * _channels ).CopyTo( destination );
			_ring.AsSpan( 0, (got - first) * _channels ).CopyTo( destination[(first * _channels)..] );
			Drop( got );
		}
		StreamingService.Wake();
		return got;
	}

	// Under _lock.
	void Drop( int frames )
	{
		var seg = _segments[_segHead];
		_head = (_head + frames) % _capacity;
		_count -= frames;
		if ( frames == seg.Frames )
		{
			_segHead = (_segHead + 1) % MaxSegments;
			_segCount--;
			_position = _segCount > 0 ? _segments[_segHead].Start : seg.Start + frames;
		}
		else
		{
			_segments[_segHead] = (seg.Start + frames, seg.Frames - frames);
			_position = seg.Start + frames;
		}
	}

	public void Seek( long frame )
	{
		lock ( _lock )
		{
			if ( frame == _position && _pendingSeek < 0 && !_seekPending ) return;

			for ( var i = 0; i < _segCount; i++ )
			{
				var seg = _segments[(_segHead + i) % MaxSegments];
				if ( frame < seg.Start || frame >= seg.Start + seg.Frames ) continue;
				for ( var k = 0; k < i; k++ ) Drop( _segments[_segHead].Frames );
				if ( frame > _segments[_segHead].Start ) Drop( (int)(frame - _segments[_segHead].Start) );
				return;
			}

			Flush( frame );
		}
		// Off the mixing thread a bounded seek is served here, unless the worker is using the decoder right now.
		if ( _boundedSeek && !MixThread.IsCurrent ) Work( PrimeFrames );
		StreamingService.Wake();
	}

	public void SetLoop( long start, long end )
	{
		lock ( _lock )
		{
			if ( start == _loopStart && end == _loopEnd ) return;
			_loopStart = start;
			_loopEnd = end;

			// What's decoded ahead is still right if it hasn't wrapped and doesn't reach past the new loop's end (the
			// first block, decoded before the voice said where its loop is, usually). Otherwise decode again from here.
			var lastEnd = _segCount > 0 ? _segments[(_segHead + _segCount - 1) % MaxSegments] : default;
			var linear = _segCount == 0 || (_segCount == 1 && lastEnd.Start + lastEnd.Frames == _decodeAt);
			var withinLoop = end < 0 || _decodeAt <= end;
			if ( _pendingSeek < 0 && !(linear && withinLoop) ) Flush( _position );
			else _ended = _ended && end < 0;
		}
		StreamingService.Wake();
	}

	// Under _lock.
	void Flush( long frame )
	{
		_head = 0;
		_count = 0;
		_segHead = 0;
		_segCount = 0;
		_position = frame;
		_pendingSeek = frame;
		_seekPending = true;
		_ended = false;
		_generation++;
	}

	internal bool WantsUrgentWork
	{
		get
		{
			lock ( _lock ) return !_disposed && !_failed && (_pendingSeek >= 0 || (!_ended && _count < Chunk && _segCount < MaxSegments));
		}
	}

	internal bool WantsWork
	{
		get
		{
			lock ( _lock ) return !_disposed && !_failed && (_pendingSeek >= 0 || (!_ended && _capacity - _count >= Chunk && _segCount < MaxSegments));
		}
	}

	// Never waits for the decoder: false when another thread holds it.
	internal bool Work( int limit = Chunk )
	{
		if ( Interlocked.CompareExchange( ref _owner, Busy, Free ) != Free ) return false;
		try
		{
			return Step( limit );
		}
		catch ( Exception e )
		{
			AudioDiagnostics.Report( $"Streaming decode failed: {e.GetType().Name}: {e.Message}" );
			lock ( _lock ) _failed = true;
			return false;
		}
		finally
		{
			Interlocked.Exchange( ref _owner, Free );
			if ( _disposed ) ReleaseDecoder();
		}
	}

	bool Step( int limit )
	{
		long seek, loopStart, loopEnd, at;
		int generation, room;
		lock ( _lock )
		{
			if ( _disposed || _failed ) return false;
			seek = _pendingSeek;
			_pendingSeek = -1;
			generation = _generation;
			loopStart = _loopStart;
			loopEnd = _loopEnd;
			room = _segCount < MaxSegments ? _capacity - _count : 0;
			if ( seek < 0 && (_ended || room < Chunk) ) return false;
			if ( seek >= 0 ) _decodeAt = seek;
			at = _decodeAt;
		}

		if ( seek >= 0 ) _decoder.Seek( seek );
		var want = Math.Min( limit, room );
		if ( loopEnd > loopStart && at < loopEnd ) want = (int)Math.Min( want, loopEnd - at );
		var got = want > 0 ? _decoder.Read( _chunk.AsSpan( 0, want * _channels ) ) : 0;
		if ( got > 0 ) AudioDecoders.Sanitize( _chunk.AsSpan( 0, got * _channels ) );
		if ( got == 0 && _decoder is IGuardedDecoder { Failed: true } )
		{
			AudioDiagnostics.Report( "Streaming decode failed: the sound's data stopped decoding" );
			lock ( _lock ) _failed = true;
			return false;
		}

		var wrap = false;
		lock ( _lock )
		{
			if ( _disposed ) return false;
			if ( generation != _generation ) return true; // a seek came in meanwhile: this chunk is stale

			// The loop may have changed while decoding: hold the chunk to the loop as it is now.
			loopStart = _loopStart;
			loopEnd = _loopEnd;
			if ( loopEnd > loopStart && at < loopEnd && at + got > loopEnd ) got = (int)(loopEnd - at);
			if ( got > 0 ) Append( at, got );
			_decodeAt = at + got;
			var atLoopEnd = loopEnd > loopStart && _decodeAt >= loopEnd;
			if ( atLoopEnd || got == 0 )
			{
				if ( loopEnd > loopStart && loopStart >= 0 && !(got == 0 && at == loopStart) ) { wrap = true; _decodeAt = loopStart; }
				else _ended = true;
			}
			if ( _count > 0 || _ended ) _seekPending = false;
		}

		if ( wrap ) _decoder.Seek( loopStart );
		return true;
	}

	// Under _lock.
	void Append( long start, int frames )
	{
		var tail = (_head + _count) % _capacity;
		var first = Math.Min( frames, _capacity - tail );
		_chunk.AsSpan( 0, first * _channels ).CopyTo( _ring.AsSpan( tail * _channels ) );
		_chunk.AsSpan( first * _channels, (frames - first) * _channels ).CopyTo( _ring );
		_count += frames;

		if ( _segCount > 0 )
		{
			var lastIndex = (_segHead + _segCount - 1) % MaxSegments;
			var last = _segments[lastIndex];
			if ( last.Start + last.Frames == start )
			{
				_segments[lastIndex] = (last.Start, last.Frames + frames);
				return;
			}
		}
		else
		{
			_position = start;
		}
		_segments[(_segHead + _segCount) % MaxSegments] = (start, frames);
		_segCount++;
	}

	// The worker gave up on a decode that didn't return: the decoder is never touched again.
	internal void Abandon()
	{
		lock ( _lock ) _failed = true;
	}

	void ReleaseDecoder()
	{
		if ( Interlocked.CompareExchange( ref _owner, Released, Free ) != Free ) return;
		_decoder.Dispose();
		ArrayPool<float>.Shared.Return( _chunk );
	}

	public void Dispose()
	{
		lock ( _lock )
		{
			if ( _disposed ) return;
			_disposed = true;
			// Every use of the ring is under the lock and checks for disposal, so it can go back now.
			ArrayPool<float>.Shared.Return( _ring );
		}
		StreamingService.Unregister( this );
		ReleaseDecoder();
	}
}

public static class MixThread
{
	[ThreadStatic] static bool _current;

	public static bool IsCurrent => _current;

	public static void Enter() => _current = true;
}

// A decode step running longer than StallLimit (a third-party codec that never returns) fails that one voice, and a new
// worker takes over the others; the stuck thread is a background thread and exits if its decode ever returns.
internal static class StreamingService
{
	sealed class Worker
	{
		public Thread Thread = null!;
		public volatile bool Stop;
		public long BusySince;                  // Stopwatch timestamp of the decode step in progress, 0 when idle
		public volatile StreamingCursor? Busy;
	}

	static readonly Lock _lock = new();
	static readonly List<StreamingCursor> _cursors = new();
	static readonly AutoResetEvent _wake = new( false );
	static Worker? _worker;
	static Timer? _watchdog;
	static StreamingCursor[] _snapshot = [];
	static bool _dirty;
	static long _stalls;

	internal static TimeSpan StallLimit { get; set; } = TimeSpan.FromSeconds( 2 );

	internal static long Stalls => Interlocked.Read( ref _stalls );

	internal static TimeSpan BusyFor
	{
		get
		{
			var worker = Volatile.Read( ref _worker );
			var since = worker is null ? 0 : Volatile.Read( ref worker.BusySince );
			return since == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime( since );
		}
	}

	public static void Register( StreamingCursor cursor )
	{
		lock ( _lock )
		{
			_cursors.Add( cursor );
			_dirty = true;
			if ( _worker is null || !_worker.Thread.IsAlive ) StartWorker();
		}
		Wake();
	}

	// Under _lock.
	static void StartWorker()
	{
		var worker = new Worker();
		worker.Thread = new Thread( () => Run( worker ) ) { Name = "Frtbox Audio Streaming", IsBackground = true, Priority = ThreadPriority.AboveNormal };
		_worker = worker;
		worker.Thread.Start();
		_watchdog ??= new Timer( _ => Watch(), null, 500, 500 );
	}

	public static void Unregister( StreamingCursor cursor )
	{
		lock ( _lock )
		{
			_cursors.Remove( cursor );
			_dirty = true;
		}
	}

	public static void Wake() => _wake.Set();

	public static bool IsRunning => _worker is { Thread.IsAlive: true };

	// Cursors still open stop being filled until another registers.
	public static bool Shutdown( TimeSpan timeout )
	{
		Worker? worker;
		lock ( _lock )
		{
			worker = _worker;
			_worker = null;
			_watchdog?.Dispose();
			_watchdog = null;
			if ( worker is not null ) worker.Stop = true;
		}
		_wake.Set();
		return worker is null || worker.Thread.Join( timeout );
	}

	static void Watch()
	{
		SoundVoice.ReportStarves();
		lock ( _lock )
		{
			var worker = _worker;
			var since = worker is null ? 0 : Volatile.Read( ref worker.BusySince );
			if ( worker is null || since == 0 || Stopwatch.GetElapsedTime( since ) < StallLimit ) return;
			worker.Stop = true;
			worker.Busy?.Abandon();
			Interlocked.Increment( ref _stalls );
			StartWorker();
		}
		AudioDiagnostics.Report( $"A streamed sound's decoder ran for over {StallLimit.TotalSeconds:F0} s: that voice is stopped and a new streaming thread serves the rest" );
		Wake();
	}

	static void Run( Worker me )
	{
		while ( !me.Stop )
		{
			StreamingCursor[] cursors;
			lock ( _lock )
			{
				if ( _dirty ) { _snapshot = _cursors.ToArray(); _dirty = false; }
				cursors = _snapshot;
			}

			var busy = false;
			try
			{
				// Seeks and nearly empty rings first: a voice is waiting on them.
				foreach ( var cursor in cursors )
					if ( !me.Stop && cursor.WantsUrgentWork ) busy |= Step( me, cursor );
				if ( !busy )
					foreach ( var cursor in cursors )
						if ( !me.Stop && cursor.WantsWork ) busy |= Step( me, cursor );
			}
			catch ( Exception e )
			{
				AudioDiagnostics.Report( $"Streaming worker: {e}" );
			}

			if ( !busy && !me.Stop ) _wake.WaitOne( 50 );
		}
	}

	static bool Step( Worker me, StreamingCursor cursor )
	{
		me.Busy = cursor;
		Volatile.Write( ref me.BusySince, Stopwatch.GetTimestamp() );
		try
		{
			return cursor.Work();
		}
		finally
		{
			Volatile.Write( ref me.BusySince, 0 );
			me.Busy = null;
		}
	}
}

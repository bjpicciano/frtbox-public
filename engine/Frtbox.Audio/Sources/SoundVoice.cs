using Frtbox.Audio.Decoding;

namespace Frtbox.Audio;

public record struct VoiceIndexState( uint PacketIndex, uint BufferSampleOffset, uint SampleFracOffset, uint DelaySamples );

// Disposal must not overlap a ReadToBuffer; the managed side already queues it until the mix is done. Nothing a source
// file does can throw out of a voice: an exception from its data fails the voice, which then reads silence.
public sealed class SoundVoice : IDisposable
{
	public static ResamplerQuality DefaultQuality { get; set; } = ResamplerQuality.Auto;

	// Beyond this factor either way cubic's aliasing and dulling become audible.
	public static double CubicRatioLimit { get; set; } = 1.25;

	static SoundVoice() => Resampler.PrepareTables();

	// 16× covers a 192 kHz source at pitch 3.7.
	public const double MaxStep = 16;

	const int Slack = 2;

	readonly SoundSource _source;
	readonly ISampleCursor? _cursor;
	readonly int _channels;
	readonly AudioStreamSource? _stream;

	float[][] _window;
	long[] _sourceIndex;
	int _count;
	double _pos;
	int _endIndex = int.MaxValue;
	float[] _scratch;
	int _history;
	long _seekTarget;
	int _seekPad = -1;

	public static long StarvedBuffers => Interlocked.Read( ref _starved );
	static long _starved;
	static long _starvedReported;
	static long _lastStarvedReport;
	static SoundSource? _lastStarved;

	public static long PendingSeekBuffers => Interlocked.Read( ref _pendingSeeks );
	static long _pendingSeeks;

	bool _looping;
	long _loopStart;
	long _loopEnd;
	long _sampleEnd;
	int _delayFrames;
	float _timeScale = 1;
	bool _finished;

	internal SoundVoice( SoundSource source, ISampleCursor cursor )
	{
		_source = source;
		_cursor = cursor;
		_stream = source.Stream;
		_channels = source.Channels;
		Quality = DefaultQuality;
		_loopStart = source.LoopStart;
		_loopEnd = source.LoopEnd > 0 ? source.LoopEnd : source.Frames;
		_looping = _loopStart >= 0 && source.Frames > 0;
		_window = new float[_channels][];
		for ( var c = 0; c < _channels; c++ ) _window[c] = new float[4096];
		_sourceIndex = new long[4096];
		_scratch = new float[1024 * _channels];
		// Enough history for this quality up to 2.5× the source's natural step, so ordinary pitch changes never widen it.
		_history = Resampler.HalfWidth( Quality, 2.5 * source.SampleRate / MixFormat.SampleRate ) + Slack;
		try
		{
			UpdateCursorLoop();
			ResetWindow( 0 );
		}
		catch ( Exception e )
		{
			Fail( e );
		}
	}

	void Fail( Exception e )
	{
		if ( IsFailed ) return;
		IsFailed = true;
		_finished = true;
		AudioDiagnostics.Report( $"Voice of \"{_source.Name}\" stopped: {e.GetType().Name}: {e.Message}" );
	}

	void UpdateCursorLoop()
	{
		if ( _cursor is null ) return;
		if ( _looping && _sampleEnd == 0 && _loopEnd > _loopStart ) _cursor.SetLoop( _loopStart, _loopEnd );
		else _cursor.SetLoop( -1, -1 );
	}

	SoundVoice( SoundSource source )
	{
		_source = source;
		_channels = source.Channels;
		_window = [];
		_sourceIndex = [];
		_scratch = [];
		IsFailed = true;
	}

	// Never ready, never mixing, as the native engine's failed mixers behaved.
	internal static SoundVoice Failed( SoundSource source ) => new( source );

	public SoundSource Source => _source;
	public ResamplerQuality Quality { get; set; }
	public bool IsFailed { get; private set; }

	public int ChannelCount => _channels;

	public long SampleCount => _source.Frames;

	public bool IsReadyToMix => !IsFailed;

	public bool ShouldContinueMixing => !IsFailed && !_finished;

	public bool IsLooping => _looping;

	public bool SeekPending => !IsFailed && _cursor is { SeekPending: true };

	// Setting it seeks and clears a pending delay.
	public long SamplePosition
	{
		get
		{
			if ( IsFailed ) return 0;
			if ( (int)_pos >= _count ) return _seekTarget; // a seek a streamed source hasn't served yet
			return _sourceIndex[Math.Max( 0, (int)_pos )];
		}
		set => Seek( value );
	}

	// 0 clears it. Ends the sound even when it loops.
	public void SetSampleEnd( long frame )
	{
		_sampleEnd = frame > 0 && (_source.Frames < 0 || frame < _source.Frames) ? frame : 0;
		Guard( UpdateCursorLoop );
	}

	void Guard( Action action )
	{
		if ( IsFailed ) return;
		try
		{
			action();
		}
		catch ( Exception e )
		{
			Fail( e );
		}
	}

	// Positive delays the start by that many source frames, negative skips ahead.
	public void DelayOrSkipSamples( int frames )
	{
		if ( frames > 0 )
			_delayFrames += (int)Math.Round( frames * (double)MixFormat.SampleRate / _source.SampleRate );
		else if ( frames < 0 )
			Seek( SamplePosition - frames );
	}

	public bool SetTimeScale( float scale )
	{
		if ( !(scale > 0) || float.IsInfinity( scale ) ) return false;
		_timeScale = scale;
		return true;
	}

	// Enabling a sound without a loop region loops all of it.
	public void EnableLooping( bool enable )
	{
		if ( _source.Frames <= 0 ) return;
		if ( enable && _loopStart < 0 )
		{
			_loopStart = 0;
			_loopEnd = _source.Frames;
		}
		_looping = enable;
		Guard( UpdateCursorLoop );
	}

	public int GetPositionForSave() => (int)SamplePosition;
	public void SetPositionFromSaved( int position ) => Seek( position );

	public VoiceIndexState GetIndexState()
	{
		var frac = _count == 0 ? 0 : (uint)((_pos - Math.Floor( _pos )) * uint.MaxValue);
		var delay = (uint)Math.Round( _delayFrames * (double)_source.SampleRate / MixFormat.SampleRate );
		return new VoiceIndexState( 0, (uint)SamplePosition, frac, delay );
	}

	public void UpdateIndexState( VoiceIndexState state )
	{
		Seek( state.BufferSampleOffset );
		_delayFrames = 0;
		DelayOrSkipSamples( (int)state.DelaySamples );
	}

	void Seek( long frame )
	{
		if ( IsFailed ) return;
		if ( _source.Frames >= 0 ) frame = Math.Clamp( frame, 0, _source.Frames );
		_delayFrames = 0;
		try
		{
			ResetWindow( Math.Max( 0, frame ) );
		}
		catch ( Exception e )
		{
			Fail( e );
		}
	}

	void ResetWindow( long frame )
	{
		_finished = false;
		_endIndex = int.MaxValue;
		_count = 0;
		_seekPad = -1;
		// Real frames before the target for the kernel's history, where they can be had at once. A streamed cursor
		// starts exactly at the target (its history is silence), so its audio resumes there and nowhere earlier.
		var random = _cursor!.RandomAccess;
		var lead = random ? (int)Math.Min( frame, _history ) : 0;
		EnsureCapacity( _history + 1 );
		for ( var c = 0; c < _channels; c++ ) _window[c].AsSpan( 0, _history - lead ).Clear();
		_sourceIndex.AsSpan( 0, _history - lead ).Fill( frame );
		_count = _history - lead;
		if ( _stream is null ) _cursor.Seek( frame - lead );
		_seekTarget = frame;
		// One past the history, so the frame at the read position is in the window and SamplePosition reports it. A
		// streamed source may not have it yet: what's missing is read at the next mix, so the seek stays exact.
		Fill( random ? _history + 1 : _history, padStarved: false );
		_pos = _history;
	}

	void GrowHistory( int history )
	{
		var add = history - _history;
		var behind = (int)_pos;
		if ( behind < history )
		{
			var shift = history - behind;
			EnsureCapacity( _count + shift );
			for ( var c = 0; c < _channels; c++ )
			{
				_window[c].AsSpan( 0, _count ).CopyTo( _window[c].AsSpan( shift ) );
				_window[c].AsSpan( 0, shift ).Clear();
			}
			_sourceIndex.AsSpan( 0, _count ).CopyTo( _sourceIndex.AsSpan( shift ) );
			_sourceIndex.AsSpan( 0, shift ).Fill( _sourceIndex[shift] );
			_count += shift;
			_pos += shift;
			if ( _endIndex != int.MaxValue ) _endIndex += shift;
			if ( _seekPad >= 0 ) _seekPad += shift;
		}
		_history += Math.Max( 0, add );
	}

	[System.Runtime.CompilerServices.MethodImpl( System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization )]
	public void ReadToBuffer( float pitch, MixBufferSet output )
	{
		try
		{
			Mix( pitch, output );
		}
		catch ( Exception e )
		{
			Fail( e );
			for ( var c = 0; c < Math.Min( _channels, output.ChannelCount ); c++ ) output.Channel( c ).Clear();
		}
	}

	public void Advance( float pitch )
	{
		try
		{
			Mix( pitch, null );
		}
		catch ( Exception e )
		{
			Fail( e );
		}
	}

	[System.Runtime.CompilerServices.MethodImpl( System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization )]
	void Mix( float pitch, MixBufferSet? output )
	{
		var channels = output is null ? 0 : Math.Min( _channels, output.ChannelCount );
		if ( IsFailed || _finished )
		{
			for ( var c = 0; c < channels; c++ ) output!.Channel( c ).Clear();
			return;
		}

		const int frames = MixFormat.BufferFrames;
		var o = 0;
		if ( _delayFrames > 0 )
		{
			o = Math.Min( _delayFrames, frames );
			for ( var c = 0; c < channels; c++ ) output!.Channel( c )[..o].Clear();
			_delayFrames -= o;
			if ( o == frames ) return;
		}

		if ( _stream is { IsPaused: true } )
		{
			for ( var c = 0; c < channels; c++ ) output!.Channel( c )[o..].Clear();
			return;
		}

		var step = (double)_source.SampleRate / MixFormat.SampleRate * (pitch > 0 ? pitch : 1) * _timeScale;
		step = Math.Clamp( step, 1.0 / 256, MaxStep );
		var n = frames - o;

		var quality = Quality;
		if ( quality == ResamplerQuality.Auto )
			quality = step <= CubicRatioLimit && step >= 1 / CubicRatioLimit ? ResamplerQuality.Cubic : ResamplerQuality.Sinc;
		var reach = Resampler.HalfWidth( quality, step ) + Slack;
		if ( reach > _history ) GrowHistory( reach );
		Compact();
		var needed = (int)Math.Floor( _pos + step * (n - 1) ) + reach + 1;
		Fill( needed, padStarved: true );

		for ( var c = 0; c < channels; c++ )
			Resampler.Process( _window[c].AsSpan( 0, _count ), _pos, step, output!.Channel( c )[o..], quality );

		_pos += step * n;
		if ( (int)_pos >= _endIndex ) _finished = true;
	}

	void Compact()
	{
		var drop = (int)_pos - _history;
		if ( drop <= 0 ) return;
		var keep = _count - drop;
		for ( var c = 0; c < _channels; c++ ) _window[c].AsSpan( drop, keep ).CopyTo( _window[c] );
		_sourceIndex.AsSpan( drop, keep ).CopyTo( _sourceIndex );
		_count = keep;
		_pos -= drop;
		if ( _endIndex != int.MaxValue ) _endIndex -= drop;
		if ( _seekPad >= 0 ) _seekPad = Math.Max( 0, _seekPad - drop );
	}

	void EnsureCapacity( int frames )
	{
		if ( _sourceIndex.Length >= frames ) return;
		var size = Math.Max( frames, _sourceIndex.Length * 2 );
		for ( var c = 0; c < _channels; c++ ) Array.Resize( ref _window[c], size );
		Array.Resize( ref _sourceIndex, size );
	}

	[System.Runtime.CompilerServices.MethodImpl( System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization )]
	void Fill( int needed, bool padStarved )
	{
		EnsureCapacity( needed );
		if ( _seekPad >= 0 )
		{
			// Silence was padded past the read position (the kernel's reach) while a streamed seek waited: drop the part
			// not yet played, so the target's frames follow the silence that was, on a buffer boundary at pitch 1.
			_count = Math.Min( _count, Math.Max( _seekPad, (int)Math.Ceiling( _pos ) ) );
			_seekPad = -1;
		}
		var cursor = _cursor!;
		var guard = 0;
		while ( _count < needed )
		{
			if ( _endIndex != int.MaxValue )
			{
				PadSilence( needed - _count, _endIndex > 0 ? _sourceIndex[_endIndex - 1] + 1 : 0 );
				return;
			}

			var at = cursor.Position;
			var limit = Limit();
			var want = needed - _count;
			if ( limit >= 0 ) want = (int)Math.Min( want, limit - at );
			want = Math.Min( want, _scratch.Length / _channels );

			// Taken before the read: a seek the worker serves between an empty read and a later look would pass for a starve.
			var seekPending = _stream is null && !cursor.RandomAccess && cursor.SeekPending;
			var got = want > 0 ? cursor.Read( _scratch.AsSpan( 0, want * _channels ) ) : 0;
			if ( got > 0 )
			{
				for ( var c = 0; c < _channels; c++ )
				{
					var dst = _window[c].AsSpan( _count, got );
					for ( var i = 0; i < got; i++ ) dst[i] = _scratch[i * _channels + c];
				}
				for ( var i = 0; i < got; i++ ) _sourceIndex[_count + i] = at + i;
				_count += got;
				guard = 0;
				continue;
			}

			if ( _stream is not null || (want > 0 && !cursor.EndOfData) )
			{
				// A live stream that's run dry, or a streamed sound whose decoder hasn't caught up with a seek or with the
				// voice: silence until more arrives, never a wait. A closed stream ends once drained.
				if ( cursor.EndOfData ) MarkEnd();
				else if ( !padStarved ) return;
				else
				{
					if ( _stream is null )
					{
						if ( seekPending )
						{
							Interlocked.Increment( ref _pendingSeeks );
							_seekPad = _count;
						}
						else Starved();
					}
					PadSilence( needed - _count, at );
				}
				continue;
			}

			if ( cursor.Failed ) throw new AudioFormatException( "The sound's data stopped decoding" );

			if ( _looping && _sampleEnd == 0 && _loopEnd > _loopStart && ++guard < 4 )
			{
				cursor.Seek( _loopStart );
				continue;
			}
			MarkEnd();
		}
	}

	// Reported off the mixing thread by ReportStarves, since a message allocates.
	void Starved()
	{
		Interlocked.Increment( ref _starved );
		Volatile.Write( ref _lastStarved, _source );
	}

	internal static void ReportStarves()
	{
		var now = Environment.TickCount64;
		var count = Interlocked.Read( ref _starved );
		if ( count == Interlocked.Read( ref _starvedReported ) || now - Interlocked.Read( ref _lastStarvedReport ) < 1000 ) return;
		Interlocked.Exchange( ref _starvedReported, count );
		Interlocked.Exchange( ref _lastStarvedReport, now );
		AudioDiagnostics.Report( $"Streamed sound \"{Volatile.Read( ref _lastStarved )?.Name}\" wasn't decoded in time: silence inserted ({count} buffers so far)" );
	}

	long Limit()
	{
		if ( _sampleEnd > 0 ) return _sampleEnd;
		if ( _looping ) return _loopEnd;
		return _source.Frames;
	}

	void MarkEnd()
	{
		_endIndex = _count;
	}

	void PadSilence( int frames, long sourceIndex )
	{
		for ( var c = 0; c < _channels; c++ ) _window[c].AsSpan( _count, frames ).Clear();
		_sourceIndex.AsSpan( _count, frames ).Fill( sourceIndex );
		_count += frames;
	}

	public void Dispose() => _cursor?.Dispose();
}

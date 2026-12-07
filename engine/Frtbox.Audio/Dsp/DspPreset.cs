namespace Frtbox.Audio.Dsp;

// The processor types are our own designs following each parameter's meaning, so the presets (DspFactory) keep their
// character without matching the original DSP sample for sample.
public sealed class DspPreset
{
	readonly List<(int Type, float[] Parameters)> _stages = new();
	readonly List<int> _unsupported = new();

	public DspPreset( string name )
	{
		Name = name;
	}

	public string Name { get; }
	public bool IsSealed { get; private set; }
	public IReadOnlyList<int> Unsupported => _unsupported;

	public const int Delay = 1, Reverb = 2, Filter = 3, ModDelay = 9, Diffusor = 10, Amplifier = 11;

	public void AddProcessor( int type, ReadOnlySpan<float> parameters )
	{
		if ( IsSealed ) throw new InvalidOperationException( "Preset is already built" );
		if ( type is Delay or Reverb or Filter or ModDelay or Diffusor or Amplifier ) _stages.Add( (type, parameters.ToArray()) );
		else _unsupported.Add( type );
	}

	public void FinishBuilding() => IsSealed = true;

	public DspInstance Instantiate( int channels )
	{
		IsSealed = true;
		return new DspInstance( this, channels, _stages );
	}
}

public sealed class DspInstance : IDisposable
{
	readonly IStage[][] _chains;
	readonly float[] _scratch = new float[MixFormat.BufferFrames];

	internal DspInstance( DspPreset preset, int channels, List<(int Type, float[] Parameters)> stages )
	{
		Preset = preset;
		if ( channels is < 1 or > MixFormat.MaxChannels ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		_chains = new IStage[channels][];
		for ( var c = 0; c < channels; c++ )
			_chains[c] = stages.Select( s => Stage.Create( s.Type, s.Parameters, c ) ).ToArray();
	}

	public DspPreset Preset { get; }
	public int Channels => _chains.Length;

	// Input and output may be the same buffer.
	public void ProcessChannel( int channel, ReadOnlySpan<float> input, Span<float> output )
	{
		if ( channel < 0 || channel >= _chains.Length ) { input.CopyTo( output ); return; }
		var n = Math.Min( input.Length, output.Length );
		var work = _scratch.AsSpan( 0, n );
		input[..n].CopyTo( work );
		foreach ( var stage in _chains[channel] ) stage.Process( work );
		work.CopyTo( output );
	}

	public void Dispose() { }
}

interface IStage
{
	void Process( Span<float> buffer );
}

static class Stage
{
	const float Rate = MixFormat.SampleRate;

	public static float P( float[] p, int i, float fallback = 0 ) => i < p.Length ? p[i] : fallback;

	public static int Frames( float ms ) => Math.Max( 1, (int)(ms / 1000 * Rate) );

	public static IStage Create( int type, float[] p, int channel ) => type switch
	{
		DspPreset.Delay => new DelayStage( p ),
		DspPreset.Reverb => new ReverbStage( p, channel ),
		DspPreset.Filter => new FilterStage( p ),
		DspPreset.ModDelay => new ModDelayStage( p, channel ),
		DspPreset.Diffusor => new DiffusorStage( p, channel ),
		_ => new AmplifierStage( p, channel ),
	};

	public static Biquad MakeFilter( float type, float cutoff, float quality ) =>
		Biquad.Create( (int)type switch { 1 => FilterKind.HighPass, 2 => FilterKind.BandPass, _ => FilterKind.LowPass }, cutoff, 0.5 + 0.5 * Math.Clamp( quality, 0, 3 ) );
}

// Type 1: delay type, ms, feedback, gain, filter type, cutoff, width, quality, taps.
sealed class DelayStage : IStage
{
	readonly DelayLine _line;
	readonly int _delay;
	readonly float _feedback, _gain;
	readonly bool _filtered;
	Biquad _filter;

	public DelayStage( float[] p )
	{
		_delay = Stage.Frames( Stage.P( p, 1, 100 ) );
		_line = new DelayLine( _delay + 1 );
		_feedback = Math.Clamp( Stage.P( p, 2 ), 0, 0.98f );
		_gain = Stage.P( p, 3, 1 );
		var delayType = (int)Stage.P( p, 0 );
		_filtered = delayType is 2 or 4 or 5 or 6 && Stage.P( p, 5 ) > 0;
		if ( _filtered ) _filter = Stage.MakeFilter( Stage.P( p, 4 ), Stage.P( p, 5 ), Stage.P( p, 7 ) );
	}

	public void Process( Span<float> b )
	{
		for ( var i = 0; i < b.Length; i++ )
		{
			var echo = _line.Read( _delay );
			if ( _filtered ) echo = _filter.Process( echo );
			_line.Write( b[i] + echo * _feedback );
			b[i] += echo * _gain;
		}
	}
}

// Type 2: max ms, min ms, count, feedback, gain, cutoff, parallel, mod depth ms, mod rate Hz.
sealed class ReverbStage : IStage
{
	readonly DelayLine[] _lines;
	readonly float[] _lengths;
	readonly OnePole[] _damping;
	readonly float _feedback, _wet, _modDepth, _modStep;
	float _modPhase;

	public ReverbStage( float[] p, int channel )
	{
		var max = Stage.P( p, 0, 80 );
		var min = Stage.P( p, 1, 30 );
		var count = Math.Clamp( (int)Stage.P( p, 2, 4 ), 1, 12 );
		_feedback = Math.Clamp( Stage.P( p, 3, 0.85f ), 0, 0.98f );
		var gain = Stage.P( p, 4, 1 );
		var cutoff = Stage.P( p, 5, 4000 );
		_modDepth = Math.Max( 0, Stage.P( p, 7 ) ) / 1000 * MixFormat.SampleRate;
		_modStep = Stage.P( p, 8 ) / MixFormat.SampleRate;

		_lines = new DelayLine[count];
		_lengths = new float[count];
		_damping = new OnePole[count];
		// Spread lengths between min and max, offset per channel so stereo decorrelates.
		for ( var i = 0; i < count; i++ )
		{
			var t = count == 1 ? 0 : i / (float)(count - 1);
			var ms = min + (max - min) * t + channel * 1.7f;
			_lengths[i] = Stage.Frames( ms );
			_lines[i] = new DelayLine( (int)(_lengths[i] + _modDepth + 2) );
			_damping[i].SetCutoff( cutoff );
		}
		// Feedback near 1 piles energy up: scale the wet sum so the tail sits near the dry level.
		_wet = gain * (1 - _feedback) * 2.5f / MathF.Sqrt( count );
	}

	public void Process( Span<float> b )
	{
		for ( var i = 0; i < b.Length; i++ )
		{
			var x = b[i];
			_modPhase += _modStep;
			if ( _modPhase >= 1 ) _modPhase -= 1;
			var mod = _modDepth > 0 ? (MathF.Sin( 2 * MathF.PI * _modPhase ) * 0.5f + 0.5f) * _modDepth : 0;
			float sum = 0;
			for ( var k = 0; k < _lines.Length; k++ )
			{
				// Odd lines swing the other way, so the modulation doesn't move the whole tail at once.
				var y = _lines[k].Read( _lengths[k] + (k % 2 == 0 ? mod : _modDepth - mod) );
				y = _damping[k].Process( y );
				_lines[k].Write( x + y * _feedback );
				sum += y;
			}
			b[i] = x + sum * _wet;
		}
	}
}

// Type 3: filter type, cutoff, width, quality, gain.
sealed class FilterStage( float[] p ) : IStage
{
	Biquad _filter = Stage.MakeFilter( Stage.P( p, 0 ), Stage.P( p, 1, 1000 ), Stage.P( p, 3 ) );
	readonly float _gain = Stage.P( p, 4, 1 );

	public void Process( Span<float> b )
	{
		for ( var i = 0; i < b.Length; i++ ) b[i] = _filter.Process( b[i] ) * _gain;
	}
}

// Type 9: delay type, ms, feedback, gain, filter type, cutoff, width, quality, mod rate, mod depth, glide, mix.
sealed class ModDelayStage : IStage
{
	readonly DelayLine _line;
	readonly float _delay, _feedback, _gain, _depth, _step, _mix;
	readonly bool _filtered;
	Biquad _filter;
	float _phase;

	public ModDelayStage( float[] p, int channel )
	{
		_delay = Stage.Frames( Stage.P( p, 1, 100 ) );
		_feedback = Math.Clamp( Stage.P( p, 2 ), 0, 0.98f );
		_gain = Stage.P( p, 3, 1 );
		_step = Stage.P( p, 8 ) / MixFormat.SampleRate;
		_depth = Math.Clamp( Stage.P( p, 9 ), 0, 1 ) * _delay * 0.5f;
		_mix = Math.Clamp( Stage.P( p, 11, 1 ), 0, 1 );
		_line = new DelayLine( (int)(_delay + _depth + 2) );
		_filtered = Stage.P( p, 5 ) > 0;
		if ( _filtered ) _filter = Stage.MakeFilter( Stage.P( p, 4 ), Stage.P( p, 5 ), Stage.P( p, 7 ) );
		_phase = channel * 0.25f;
	}

	public void Process( Span<float> b )
	{
		for ( var i = 0; i < b.Length; i++ )
		{
			_phase += _step;
			if ( _phase >= 1 ) _phase -= 1;
			var d = _delay + _depth * MathF.Sin( 2 * MathF.PI * _phase );
			var echo = _line.Read( Math.Max( 1, d ) );
			if ( _filtered ) echo = _filter.Process( echo );
			var x = b[i];
			_line.Write( x + echo * _feedback );
			b[i] = x * (1 - _mix) + (x + echo * _gain) * _mix;
		}
	}
}

// Type 10: delay scale, count, feedback scale, gain (dB).
sealed class DiffusorStage : IStage
{
	static readonly float[] BaseMs = [4.77f, 3.59f, 12.73f, 9.31f, 7.13f, 5.27f];
	readonly DelayLine[] _lines;
	readonly int[] _lengths;
	readonly float _g, _gain;

	public DiffusorStage( float[] p, int channel )
	{
		var scale = Math.Max( 0.1f, Stage.P( p, 0, 1 ) );
		var count = Math.Clamp( (int)Stage.P( p, 1, 2 ), 1, BaseMs.Length );
		_g = Math.Clamp( 0.5f + Stage.P( p, 2 ), 0, 0.9f );
		_gain = MathF.Pow( 10, Stage.P( p, 3 ) / 20 );
		_lines = new DelayLine[count];
		_lengths = new int[count];
		for ( var i = 0; i < count; i++ )
		{
			_lengths[i] = Stage.Frames( BaseMs[i] * scale + channel * 0.31f );
			_lines[i] = new DelayLine( _lengths[i] + 1 );
		}
	}

	public void Process( Span<float> b )
	{
		for ( var i = 0; i < b.Length; i++ )
		{
			var x = b[i];
			for ( var k = 0; k < _lines.Length; k++ )
			{
				var delayed = _lines[k].Read( _lengths[k] );
				var v = x + delayed * _g;
				_lines[k].Write( v );
				x = delayed - v * _g;
			}
			b[i] = x * _gain;
		}
	}
}

// Type 11: gain, distortion threshold, distortion mix, distortion feedback, mod rate, mod depth, glide, random.
sealed class AmplifierStage : IStage
{
	readonly float _gain, _threshold, _distMix, _step, _depth, _glide;
	readonly bool _random;
	readonly Random _rng;
	float _phase, _level = 1, _target = 1;

	public AmplifierStage( float[] p, int channel )
	{
		_gain = Stage.P( p, 0, 1 );
		_threshold = Stage.P( p, 1 );
		_distMix = Math.Clamp( Stage.P( p, 2 ), 0, 1 );
		_step = Stage.P( p, 4 ) / MixFormat.SampleRate;
		_depth = Math.Clamp( Stage.P( p, 5 ), 0, 1 );
		_glide = Stage.P( p, 6 ) > 0 ? 1 - MathF.Exp( -1000f / (Stage.P( p, 6 ) * MixFormat.SampleRate) ) : 1;
		_random = Stage.P( p, 7 ) != 0;
		_rng = new Random( 0x5EED + channel );
	}

	public void Process( Span<float> b )
	{
		for ( var i = 0; i < b.Length; i++ )
		{
			var x = b[i] * _gain;
			if ( _threshold > 0 && _distMix > 0 )
			{
				var clipped = MathF.Tanh( x / _threshold ) * _threshold;
				x += (clipped - x) * _distMix;
			}
			if ( _depth > 0 && _step > 0 )
			{
				_phase += _step;
				if ( _phase >= 1 )
				{
					_phase -= 1;
					if ( _random ) _target = 1 - _depth * (float)_rng.NextDouble();
				}
				if ( !_random ) _target = 1 - _depth * (0.5f - 0.5f * MathF.Cos( 2 * MathF.PI * _phase ));
				_level += (_target - _level) * _glide;
				x *= _level;
			}
			b[i] = x;
		}
	}
}

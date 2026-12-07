namespace Frtbox.Audio.Dsp;

public enum FilterKind
{
	LowPass,
	HighPass,
	BandPass,
	LowShelf,
	HighShelf,
}

// RBJ cookbook coefficients.
public struct Biquad
{
	float _b0, _b1, _b2, _a1, _a2;
	float _z1, _z2;

	public static Biquad Create( FilterKind kind, double cutoff, double q, int sampleRate = MixFormat.SampleRate )
	{
		var f = new Biquad();
		f.Set( kind, cutoff, q, sampleRate );
		return f;
	}

	// Keeps the filter's state, so the shelf can move every block without clicking.
	public void SetShelf( FilterKind kind, double corner, double gain, int sampleRate = MixFormat.SampleRate )
	{
		var a = Math.Sqrt( Math.Max( gain, 1e-6 ) ); // RBJ's A = 10^(dB/40)
		var w = 2 * Math.PI * Math.Clamp( corner, 10, sampleRate * 0.49 ) / sampleRate;
		var cos = Math.Cos( w );
		var beta = 2 * Math.Sqrt( a ) * Math.Sin( w ) / Math.Sqrt( 2 );
		double b0, b1, b2, a0, a1, a2;
		if ( kind == FilterKind.LowShelf )
		{
			b0 = a * ((a + 1) - (a - 1) * cos + beta);
			b1 = 2 * a * ((a - 1) - (a + 1) * cos);
			b2 = a * ((a + 1) - (a - 1) * cos - beta);
			a0 = (a + 1) + (a - 1) * cos + beta;
			a1 = -2 * ((a - 1) + (a + 1) * cos);
			a2 = (a + 1) + (a - 1) * cos - beta;
		}
		else
		{
			b0 = a * ((a + 1) + (a - 1) * cos + beta);
			b1 = -2 * a * ((a - 1) + (a + 1) * cos);
			b2 = a * ((a + 1) + (a - 1) * cos - beta);
			a0 = (a + 1) - (a - 1) * cos + beta;
			a1 = 2 * ((a - 1) - (a + 1) * cos);
			a2 = (a + 1) - (a - 1) * cos - beta;
		}
		_b0 = (float)(b0 / a0);
		_b1 = (float)(b1 / a0);
		_b2 = (float)(b2 / a0);
		_a1 = (float)(a1 / a0);
		_a2 = (float)(a2 / a0);
	}

	public void Set( FilterKind kind, double cutoff, double q, int sampleRate = MixFormat.SampleRate )
	{
		if ( kind is FilterKind.LowShelf or FilterKind.HighShelf ) { SetShelf( kind, cutoff, 1, sampleRate ); return; }
		cutoff = Math.Clamp( cutoff, 10, sampleRate * 0.49 );
		q = Math.Max( q, 0.05 );
		var w = 2 * Math.PI * cutoff / sampleRate;
		var cos = Math.Cos( w );
		var alpha = Math.Sin( w ) / (2 * q);
		double b0, b1, b2;
		switch ( kind )
		{
			case FilterKind.LowPass: b0 = (1 - cos) / 2; b1 = 1 - cos; b2 = b0; break;
			case FilterKind.HighPass: b0 = (1 + cos) / 2; b1 = -(1 + cos); b2 = b0; break;
			default: b0 = alpha; b1 = 0; b2 = -alpha; break;
		}
		var a0 = 1 + alpha;
		_b0 = (float)(b0 / a0);
		_b1 = (float)(b1 / a0);
		_b2 = (float)(b2 / a0);
		_a1 = (float)(-2 * cos / a0);
		_a2 = (float)((1 - alpha) / a0);
	}

	public float Process( float x )
	{
		var y = _b0 * x + _z1;
		_z1 = _b1 * x - _a1 * y + _z2;
		_z2 = _b2 * x - _a2 * y;
		return y;
	}

	public void Process( ReadOnlySpan<float> input, Span<float> output )
	{
		for ( var i = 0; i < input.Length; i++ ) output[i] = Process( input[i] );
	}

	public void Reset() => _z1 = _z2 = 0;
}

public struct OnePole
{
	float _a, _y;

	public void SetCutoff( double cutoff, int sampleRate = MixFormat.SampleRate )
	{
		_a = (float)(1 - Math.Exp( -2 * Math.PI * Math.Clamp( cutoff, 1, sampleRate * 0.49 ) / sampleRate ));
	}

	public float Process( float x ) => _y += _a * (x - _y);

	public void Reset() => _y = 0;
}

public sealed class DelayLine
{
	readonly float[] _buffer;
	int _write;

	public DelayLine( int maxFrames )
	{
		_buffer = new float[Math.Max( 2, maxFrames + 2 )];
	}

	public int Capacity => _buffer.Length - 2;

	public void Write( float x )
	{
		_buffer[_write] = x;
		if ( ++_write == _buffer.Length ) _write = 0;
	}

	// 1 = the last one written.
	public float Read( float delay )
	{
		delay = Math.Clamp( delay, 1, Capacity );
		var d = (int)delay;
		var f = delay - d;
		var i = _write - d;
		if ( i < 0 ) i += _buffer.Length;
		var j = i - 1;
		if ( j < 0 ) j += _buffer.Length;
		return _buffer[i] + (_buffer[j] - _buffer[i]) * f;
	}

	public float Read( int delay )
	{
		var i = _write - Math.Clamp( delay, 1, Capacity );
		if ( i < 0 ) i += _buffer.Length;
		return _buffer[i];
	}

	public void Clear() => Array.Clear( _buffer );
}

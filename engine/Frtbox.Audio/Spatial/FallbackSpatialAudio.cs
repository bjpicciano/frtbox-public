using System.Numerics;
using Frtbox.Audio.Dsp;

namespace Frtbox.Audio.Spatial;

// Far simpler than Steam Audio's HRTF and ray-traced propagation, but it keeps every voice audible, positioned left to
// right and attenuated as the C# mixer asks.
public sealed class FallbackSpatialAudio : ISpatialAudio
{
	public static FallbackSpatialAudio Instance { get; } = new();

	public string Name => "Fallback (panning)";
	public IBinauralEffect CreateBinaural() => new PanningEffect();
	public IDirectEffect CreateDirect() => new BandGainEffect();
	public IReverbEffect CreateReverb() => new FdnReverb();
	public IPathEffect CreatePath() => new PassThroughPath();
}

sealed class PanningEffect : IBinauralEffect
{
	readonly float[] _mono = new float[MixFormat.BufferFrames];
	float _left = -1, _right = -1, _dry = -1;

	public void Apply( Vector3 direction, float spatialBlend, bool useNearestInterpolation, MixBufferSet input, MixBufferSet output )
	{
		var blend = Math.Clamp( spatialBlend, 0, 1 );
		var length = direction.Length();
		var dir = length > 1e-6f ? direction / length : Vector3.UnitX;
		var lateral = Math.Clamp( dir.Y, -1, 1 ); // +Y is left
		var theta = (1 - lateral) * MathF.PI / 4;
		var rear = 1 - 0.25f * MathF.Max( 0, -dir.X ); // a little quieter from behind
		var left = MathF.Cos( theta ) * rear * blend;
		var right = MathF.Sin( theta ) * rear * blend;
		var dry = 1 - blend;
		if ( _left < 0 ) { _left = left; _right = right; _dry = dry; }

		var inCh = input.ChannelCount;
		var mono = _mono.AsSpan();
		input.Channel( 0 ).CopyTo( mono );
		for ( var c = 1; c < inCh; c++ ) MixOps.AddScaled( mono, input.Channel( c ), 1 );
		if ( inCh > 1 ) MixOps.Scale( mono, 1f / inCh );

		for ( var c = 0; c < output.ChannelCount; c++ )
		{
			var o = output.Channel( c );
			o.Clear();
			// Unpanned part: the voice upmixed channel by channel, as the managed fallback does.
			MixOps.AddRamped( o, input.Channel( c % inCh ), _dry, dry );
			if ( output.ChannelCount == 1 ) MixOps.AddRamped( o, mono, (_left + _right) * 0.7071f, (left + right) * 0.7071f );
			else if ( c == 0 ) MixOps.AddRamped( o, mono, _left, left );
			else if ( c == 1 ) MixOps.AddRamped( o, mono, _right, right );
		}

		_left = left;
		_right = right;
		_dry = dry;
	}

	public void Dispose() { }
}

sealed class BandGainEffect : IDirectEffect
{
	const double LowCorner = 800, HighCorner = 8000;
	const int Steps = 8;
	const float Floor = 1e-4f;
	const float MaxRatio = 32; // 30 dB
	readonly Biquad[] _low = new Biquad[MixFormat.MaxChannels];
	readonly Biquad[] _high = new Biquad[MixFormat.MaxChannels];
	float _g0 = -1, _g1, _g2;

	public void Apply( in DirectEffectParams p, MixBufferSet input, MixBufferSet output )
	{
		var g0 = p.BandGain( 0 );
		var g1 = p.BandGain( 1 );
		var g2 = p.BandGain( 2 );
		if ( _g0 < 0 ) { _g0 = g0; _g1 = g1; _g2 = g2; }
		var n = MixFormat.BufferFrames;
		var block = n / Steps;
		var channels = Math.Min( input.ChannelCount, output.ChannelCount );

		for ( var s = 0; s < Steps; s++ )
		{
			var t0 = s / (float)Steps;
			var t1 = (s + 1) / (float)Steps;
			var tm = (t0 + t1) / 2;
			// The level carries the mid gain and the shelves the others relative to it. A shelf is only accurate up to
			// about 30 dB, so the mid level is held within that of the loudest band (a silent mid band then sits 30 dB
			// down rather than taking the others with it), and the ratios are capped to match.
			float Mid( float t, float loudest ) => MathF.Max( MathF.Max( Floor, loudest / MaxRatio ), _g1 + (g1 - _g1) * t );
			var g0m = _g0 + (g0 - _g0) * tm;
			var g2m = _g2 + (g2 - _g2) * tm;
			var loudest = MathF.Max( MathF.Max( g0m, g2m ), _g1 + (g1 - _g1) * tm );
			var level = Mid( t0, loudest );
			var levelEnd = Mid( t1, loudest );
			var midM = Mid( tm, loudest );
			var lowRatio = Math.Clamp( g0m / midM, 1 / MaxRatio, MaxRatio );
			var highRatio = Math.Clamp( g2m / midM, 1 / MaxRatio, MaxRatio );
			var step = (levelEnd - level) / block;

			for ( var c = 0; c < channels; c++ )
			{
				ref var low = ref _low[c];
				ref var high = ref _high[c];
				low.SetShelf( FilterKind.LowShelf, LowCorner, lowRatio );
				high.SetShelf( FilterKind.HighShelf, HighCorner, highRatio );
				var src = input.Channel( c ).Slice( s * block, block );
				var dst = output.Channel( c ).Slice( s * block, block );
				for ( var i = 0; i < block; i++ )
				{
					var y = high.Process( low.Process( src[i] ) );
					dst[i] = y * (level + step * i);
				}
			}
		}

		for ( var c = channels; c < output.ChannelCount; c++ ) output.Channel( c ).Clear();
		_g0 = g0;
		_g1 = g1;
		_g2 = g2;
	}

	public void Dispose() { }
}

sealed class FdnReverb : IReverbEffect
{
	const int Lines = 8;
	static readonly float[] Milliseconds = [29.7f, 37.1f, 41.1f, 43.7f, 53.3f, 59.9f, 67.7f, 73.1f];
	readonly DelayLine[] _lines = new DelayLine[Lines];
	readonly int[] _lengths = new int[Lines];
	readonly float[] _b = new float[Lines], _a = new float[Lines], _state = new float[Lines];
	readonly float[] _taps = new float[Lines], _mixed = new float[Lines];

	public FdnReverb()
	{
		for ( var i = 0; i < Lines; i++ )
		{
			_lengths[i] = (int)(Milliseconds[i] / 1000 * MixFormat.SampleRate);
			_lines[i] = new DelayLine( _lengths[i] + 1 );
		}
	}

	void SetDecay( float low, float mid, float high )
	{
		if ( !(low > 0) ) low = mid;
		if ( !(high > 0) ) high = mid;
		for ( var i = 0; i < Lines; i++ )
		{
			var gLow = Loss( low, _lengths[i] );
			var gHigh = Loss( high, _lengths[i] );
			// One-pole y = b·x + a·y': DC gain b/(1-a) = gLow, Nyquist gain b/(1+a) = gHigh.
			var a = gLow + gHigh > 0 ? (gLow - gHigh) / (gLow + gHigh) : 0;
			_a[i] = a;
			_b[i] = gLow * (1 - a);
		}
	}

	static float Loss( float t60, int frames ) => t60 > 0 ? MathF.Pow( 10, -3f * frames / (t60 * MixFormat.SampleRate) ) : 0;

	public void Apply( float t60Low, float t60Mid, float t60High, MixBufferSet input, MixBufferSet output )
	{
		SetDecay( t60Low, t60Mid, t60High );
		var src = input.Channel( 0 );
		var outL = output.Channel( 0 );
		var stereo = output.ChannelCount > 1;
		var outR = stereo ? output.Channel( 1 ) : default;
		const float norm = 0.35355339f; // 1/sqrt(8)
		const float level = 0.3f;

		for ( var n = 0; n < src.Length; n++ )
		{
			for ( var i = 0; i < Lines; i++ )
			{
				var y = _lines[i].Read( _lengths[i] );
				_state[i] = _b[i] * y + _a[i] * _state[i];
				_taps[i] = _state[i];
			}

			Hadamard( _taps, _mixed );
			var x = src[n];
			for ( var i = 0; i < Lines; i++ ) _lines[i].Write( x + _mixed[i] * norm );

			var l = _taps[0] - _taps[2] + _taps[4] - _taps[6];
			var r = _taps[1] - _taps[3] + _taps[5] - _taps[7];
			if ( stereo ) { outL[n] = l * level; outR[n] = r * level; }
			else outL[n] = (l + r) * level * 0.7071f;
		}
		for ( var c = 2; c < output.ChannelCount; c++ ) output.Channel( c ).Clear();
	}

	static void Hadamard( ReadOnlySpan<float> x, Span<float> y )
	{
		Span<float> a = stackalloc float[Lines];
		x.CopyTo( a );
		for ( var h = 1; h < Lines; h *= 2 )
			for ( var i = 0; i < Lines; i += h * 2 )
				for ( var j = i; j < i + h; j++ )
				{
					var u = a[j];
					var v = a[j + h];
					a[j] = u + v;
					a[j + h] = u - v;
				}
		a.CopyTo( y );
	}

	public void Dispose() { }
}

sealed class PassThroughPath : IPathEffect
{
	public void Apply( ReadOnlySpan<float> shCoefficients, float eq0, float eq1, float eq2, MixBufferSet input, MixBufferSet output )
	{
		var gain = (eq0 + eq1 + eq2) / 3;
		var channels = Math.Min( input.ChannelCount, output.ChannelCount );
		for ( var c = 0; c < channels; c++ )
		{
			input.Channel( c ).CopyTo( output.Channel( c ) );
			MixOps.Scale( output.Channel( c ), gain );
		}
		for ( var c = channels; c < output.ChannelCount; c++ ) output.Channel( c ).Clear();
	}

	public void Dispose() { }
}

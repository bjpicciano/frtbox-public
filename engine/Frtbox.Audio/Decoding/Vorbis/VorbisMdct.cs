namespace Frtbox.Audio.Decoding;

// With M = n/2 coefficients X, the IMDCT y[t] = Σ X[k] cos(π/M (t + 1/2 + M/2)(k + 1/2)) is the DCT-IV
// u[t] = Σ X[k] cos(π/M (t + 1/2)(k + 1/2)) read with its symmetries: y[t] = u[t + M/2] for t < M/2, −u[3M/2 − 1 − t]
// up to 3M/2, and −u[t − 3M/2] after. The DCT-IV comes from K = M/2 complex values z[k] = (X[2k] + i X[M−1−2k]) w[k]
// with w[k] = e^(−iπ(k + 1/8)/M): Z = w · FFT_K(z), and then u[2p] = Re Z[p], u[M−1−2p] = −Im Z[p].
internal sealed class VorbisMdct
{
	public readonly int Size;
	readonly int _quarter;          // K, the FFT length
	readonly float[] _twiddleRe;    // w[k]
	readonly float[] _twiddleIm;
	readonly float[] _fftRe;        // e^(−2πi j/K), j < K/2
	readonly float[] _fftIm;
	readonly int[] _reverse;

	public VorbisMdct( int size )
	{
		Size = size;
		var m = size / 2;
		var k = size / 4;
		_quarter = k;
		_twiddleRe = new float[k];
		_twiddleIm = new float[k];
		for ( var i = 0; i < k; i++ )
		{
			var a = -Math.PI * (i + 0.125) / m;
			_twiddleRe[i] = (float)Math.Cos( a );
			_twiddleIm[i] = (float)Math.Sin( a );
		}
		_fftRe = new float[k / 2];
		_fftIm = new float[k / 2];
		for ( var j = 0; j < k / 2; j++ )
		{
			var a = -2 * Math.PI * j / k;
			_fftRe[j] = (float)Math.Cos( a );
			_fftIm[j] = (float)Math.Sin( a );
		}
		_reverse = new int[k];
		var bits = VorbisCodebook.ILog( (uint)k ) - 1;
		for ( var i = 0; i < k; i++ )
		{
			var r = 0;
			for ( var b = 0; b < bits; b++ ) r |= ((i >> b) & 1) << (bits - 1 - b);
			_reverse[i] = r;
		}
	}

	public void Dct4( ReadOnlySpan<float> x, Span<float> u, Span<float> re, Span<float> im )
	{
		var k = _quarter;
		var m = 2 * k;
		var twRe = _twiddleRe;
		var twIm = _twiddleIm;
		var reverse = _reverse;
		re = re[..k];
		im = im[..k];

		for ( var i = 0; i < k; i++ )
		{
			var a = x[2 * i];
			var b = x[m - 1 - 2 * i];
			var wr = twRe[i];
			var wi = twIm[i];
			var r = reverse[i];
			re[r] = a * wr - b * wi;
			im[r] = a * wi + b * wr;
		}

		// Radix-2 decimation in time; the first two stages have trivial twiddles.
		for ( var i = 0; i < k; i += 2 )
		{
			float ar = re[i], ai = im[i], br = re[i + 1], bi = im[i + 1];
			re[i] = ar + br; im[i] = ai + bi;
			re[i + 1] = ar - br; im[i + 1] = ai - bi;
		}
		if ( k >= 4 )
		{
			for ( var i = 0; i < k; i += 4 )
			{
				float ar = re[i], ai = im[i], cr = re[i + 2], ci = im[i + 2];
				re[i] = ar + cr; im[i] = ai + ci;
				re[i + 2] = ar - cr; im[i + 2] = ai - ci;
				// Twiddle −i: (br, bi)·(−i) = (bi, −br).
				float br = re[i + 1], bi = im[i + 1], dr = im[i + 3], di = -re[i + 3];
				re[i + 1] = br + dr; im[i + 1] = bi + di;
				re[i + 3] = br - dr; im[i + 3] = bi - di;
			}
		}
		var fr = _fftRe;
		var fi = _fftIm;
		for ( var size = 8; size <= k; size <<= 1 )
		{
			var half = size >> 1;
			var step = k / size;
			for ( var start = 0; start < k; start += size )
			{
				for ( int j = 0, t = 0; j < half; j++, t += step )
				{
					var p = start + j;
					var q = p + half;
					var wr = fr[t];
					var wi = fi[t];
					var qr = re[q] * wr - im[q] * wi;
					var qi = re[q] * wi + im[q] * wr;
					var pr = re[p];
					var pi = im[p];
					re[q] = pr - qr; im[q] = pi - qi;
					re[p] = pr + qr; im[p] = pi + qi;
				}
			}
		}

		for ( var p = 0; p < k; p++ )
		{
			var wr = twRe[p];
			var wi = twIm[p];
			var zr = re[p] * wr - im[p] * wi;
			var zi = re[p] * wi + im[p] * wr;
			u[2 * p] = zr;
			u[m - 1 - 2 * p] = -zi;
		}
	}
}

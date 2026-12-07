using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Frtbox.Audio;

public enum ResamplerQuality
{
	Linear,

	Cubic,

	Sinc,

	SincHigh,

	Auto,
}

// Output at position p reads frames floor(p) - HalfWidth + 1 through floor(p) + HalfWidth, which the caller keeps in the window.
public static class Resampler
{
	// 1024 keeps phase rounding below -60 dB at 10 kHz.
	const int Phases = 1024;

	public static int HalfWidth( ResamplerQuality quality, double step ) => quality switch
	{
		ResamplerQuality.Linear => 1,
		ResamplerQuality.Cubic => 2,
		_ => SincTable.TapsFor( quality, step ) / 2,
	};

	// Until a table is ready, the voices that need it resample with cubic.
	public static void PrepareTables() => SincTable.Prepare( ResamplerQuality.Sinc, 4, wait: false );

	public static void PrepareTablesNow( ResamplerQuality quality = ResamplerQuality.Sinc, double maxStep = 4 ) => SincTable.Prepare( quality, maxStep, wait: true );

	public static bool IsTableReady( ResamplerQuality quality, double step ) => SincTable.TryGet( quality, step ) is not null;

	internal static void ClearTablesForTest() => SincTable.Clear();

	public static int MaxHalfWidth => SincTable.MaxHalfWidth;

	[MethodImpl( MethodImplOptions.AggressiveOptimization )]
	public static double Process( ReadOnlySpan<float> input, double position, double step, Span<float> output, ResamplerQuality quality )
	{
		if ( step == 1.0 && position == Math.Floor( position ) )
		{
			input.Slice( (int)position, output.Length ).CopyTo( output );
			return position + output.Length;
		}

		switch ( quality )
		{
			case ResamplerQuality.Linear:
				Linear( input, position, step, output );
				break;
			case ResamplerQuality.Cubic:
				Cubic( input, position, step, output );
				break;
			default:
				// A table still being built (first use of this rate ratio) means cubic for now: never build one here.
				if ( SincTable.TryGet( quality, step ) is { } table ) Sinc( input, position, step, output, table );
				else Cubic( input, position, step, output );
				break;
		}

		return position + step * output.Length;
	}

	static void CheckWindow( int length, double position, double step, int count, int behind, int ahead )
	{
		if ( (int)position - behind < 0 || (int)(position + step * (count - 1)) + ahead >= length )
			throw new ArgumentOutOfRangeException( nameof( position ), "The window doesn't cover the kernel" );
	}

	[MethodImpl( MethodImplOptions.AggressiveOptimization )]
	static unsafe void Linear( ReadOnlySpan<float> input, double position, double step, Span<float> output )
	{
		CheckWindow( input.Length, position, step, output.Length, 0, 1 );
		var pos = (long)(position * 4294967296.0);
		var inc = (long)(step * 4294967296.0);
		fixed ( float* x = input )
		fixed ( float* o = output )
		{
			for ( var i = 0; i < output.Length; i++, pos += inc )
			{
				var n = (int)(pos >> 32);
				var f = (uint)pos * (1f / 4294967296f);
				var a = x[n];
				o[i] = a + (x[n + 1] - a) * f;
			}
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveOptimization )]
	static unsafe void Cubic( ReadOnlySpan<float> input, double position, double step, Span<float> output )
	{
		CheckWindow( input.Length, position, step, output.Length, 1, 2 );
		var pos = (long)(position * 4294967296.0);
		var inc = (long)(step * 4294967296.0);
		fixed ( float* x = input )
		fixed ( float* o = output )
		{
			for ( var i = 0; i < output.Length; i++, pos += inc )
			{
				var n = (int)(pos >> 32);
				var t = (uint)pos * (1f / 4294967296f);
				float y0 = x[n - 1], y1 = x[n], y2 = x[n + 1], y3 = x[n + 2];
				// Catmull-Rom
				var c1 = 0.5f * (y2 - y0);
				var c2 = y0 - 2.5f * y1 + 2f * y2 - 0.5f * y3;
				var c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
				o[i] = ((c3 * t + c2) * t + c1) * t + y1;
			}
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveOptimization )]
	static unsafe void Sinc( ReadOnlySpan<float> input, double position, double step, Span<float> output, SincTable table )
	{
		var taps = table.Taps;
		var half = table.HalfWidth;
		var count = output.Length;
		// The last output reads up to floor(position + step·(count-1)) + half + 1 (when its phase rounds up).
		CheckWindow( input.Length, position, step, count, half - 1, half + 1 );

		// 32.32 fixed point keeps the per-sample phase arithmetic in integers.
		var pos = (long)(position * 4294967296.0);
		var inc = (long)(step * 4294967296.0);
		fixed ( float* x0 = input )
		fixed ( float* h0 = table.Coefficients )
		fixed ( float* o = output )
		{
			var i = 0;
			// Two outputs at a time: independent accumulator chains hide the multiply-add latency.
			for ( ; i + 1 < count; i += 2, pos += 2 * inc )
			{
				Tap( pos, half, taps, x0, h0, out var xa, out var ha );
				Tap( pos + inc, half, taps, x0, h0, out var xb, out var hb );
				Dot2( xa, ha, xb, hb, taps, out o[i], out o[i + 1] );
			}
			if ( i < count )
			{
				Tap( pos, half, taps, x0, h0, out var x, out var h );
				o[i] = Dot( x, h, taps );
			}
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static unsafe void Tap( long pos, int half, int taps, float* x0, float* h0, out float* x, out float* h )
	{
		var n = (int)(pos >> 32);
		var phase = (int)(((ulong)(uint)pos + (1ul << 21)) >> 22); // 10 bits of the fraction, rounded
		if ( phase == Phases ) { phase = 0; n++; }
		x = x0 + n - half + 1;
		h = h0 + phase * taps;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static unsafe void Dot2( float* xa, float* ha, float* xb, float* hb, int count, out float a, out float b )
	{
		if ( Vector256.IsHardwareAccelerated )
		{
			var accA = Vector256<float>.Zero;
			var accB = Vector256<float>.Zero;
			for ( var k = 0; k < count; k += 8 )
			{
				accA = MultiplyAdd( Vector256.Load( xa + k ), Vector256.Load( ha + k ), accA );
				accB = MultiplyAdd( Vector256.Load( xb + k ), Vector256.Load( hb + k ), accB );
			}
			a = Vector256.Sum( accA );
			b = Vector256.Sum( accB );
			return;
		}
		a = Dot( xa, ha, count );
		b = Dot( xb, hb, count );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static unsafe float Dot( float* a, float* b, int count )
	{
		if ( Vector256.IsHardwareAccelerated )
		{
			var acc0 = Vector256<float>.Zero;
			var acc1 = Vector256<float>.Zero;
			var k = 0;
			for ( ; k + 16 <= count; k += 16 )
			{
				acc0 = MultiplyAdd( Vector256.Load( a + k ), Vector256.Load( b + k ), acc0 );
				acc1 = MultiplyAdd( Vector256.Load( a + k + 8 ), Vector256.Load( b + k + 8 ), acc1 );
			}
			for ( ; k < count; k += 8 ) acc0 = MultiplyAdd( Vector256.Load( a + k ), Vector256.Load( b + k ), acc0 );
			return Vector256.Sum( acc0 + acc1 );
		}

		if ( Vector128.IsHardwareAccelerated )
		{
			var acc = Vector128<float>.Zero;
			for ( var k = 0; k < count; k += 4 ) acc += Vector128.Load( a + k ) * Vector128.Load( b + k );
			return Vector128.Sum( acc );
		}

		float sum = 0;
		for ( var k = 0; k < count; k++ ) sum += a[k] * b[k];
		return sum;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	static Vector256<float> MultiplyAdd( Vector256<float> a, Vector256<float> b, Vector256<float> c ) =>
		Fma.IsSupported ? Fma.MultiplyAdd( a, b, c ) : a * b + c;

	// Downsampling needs the cutoff lowered to the output's Nyquist and the kernel widened by the same factor; a step uses the
	// next bucket up, cutting a little early rather than aliasing.
	sealed class SincTable
	{
		static readonly double[] Buckets = [1.0, 1.125, 1.25, 1.375, 1.5, 1.75, 2, 2.25, 2.5, 3, 3.5, 4, 5, 6, 8, 12, 16];
		static readonly SincTable?[,] _tables = new SincTable?[2, Buckets.Length];

		public static int MaxHalfWidth => 32 * (int)Buckets[^1];

		public int Taps { get; }
		public int HalfWidth => Taps / 2;
		public float[] Coefficients { get; }

		SincTable( int baseTaps, double beta, double bucket )
		{
			// Keep taps a multiple of 8 so the dot product runs whole vectors.
			Taps = (int)Math.Ceiling( baseTaps * bucket / 8 ) * 8;
			var half = Taps / 2;
			var cutoff = 0.92 / bucket; // fraction of the source Nyquist
			var i0Beta = BesselI0( beta );
			Coefficients = new float[Phases * Taps];
			for ( var phase = 0; phase < Phases; phase++ )
			{
				var frac = (double)phase / Phases;
				double sum = 0;
				var row = Coefficients.AsSpan( phase * Taps, Taps );
				for ( var j = 0; j < Taps; j++ )
				{
					var t = j - half + 1 - frac; // distance in input samples from the output point
					var x = t / half;
					var window = Math.Abs( x ) >= 1 ? 0 : BesselI0( beta * Math.Sqrt( 1 - x * x ) ) / i0Beta;
					var arg = Math.PI * cutoff * t;
					var sinc = t == 0 ? 1 : Math.Sin( arg ) / arg;
					var h = cutoff * sinc * window;
					row[j] = (float)h;
					sum += h;
				}
				// Unity gain at DC for every phase, so a constant stays constant whatever the fraction.
				for ( var j = 0; j < Taps; j++ ) row[j] = (float)(row[j] / sum);
			}
		}

		static readonly int[,] _building = new int[2, Buckets.Length];

		static int Bucket( double step )
		{
			var b = 0;
			while ( b < Buckets.Length - 1 && Buckets[b] < step - 1e-9 ) b++;
			return b;
		}

		static int Base( int q ) => q == 1 ? 64 : 32;

		public static int TapsFor( ResamplerQuality quality, double step ) =>
			(int)Math.Ceiling( Base( quality == ResamplerQuality.SincHigh ? 1 : 0 ) * Buckets[Bucket( step )] / 8 ) * 8;

		public static SincTable? TryGet( ResamplerQuality quality, double step )
		{
			var q = quality == ResamplerQuality.SincHigh ? 1 : 0;
			var b = Bucket( step );
			var table = Volatile.Read( ref _tables[q, b] );
			if ( table is null ) Build( q, b, wait: false );
			return table;
		}

		public static void Build( int q, int b, bool wait )
		{
			if ( Volatile.Read( ref _tables[q, b] ) is not null ) return;
			if ( Interlocked.Exchange( ref _building[q, b], 1 ) == 1 )
			{
				if ( !wait ) return;
				while ( Volatile.Read( ref _tables[q, b] ) is null ) Thread.Sleep( 1 );
				return;
			}
			void Make() => Volatile.Write( ref _tables[q, b], q == 1 ? new SincTable( 64, 8.0, Buckets[b] ) : new SincTable( 32, 6.0, Buckets[b] ) );
			if ( wait ) Make();
			else ThreadPool.UnsafeQueueUserWorkItem( _ => Make(), null );
		}

		public static bool Prepare( ResamplerQuality quality, double maxStep, bool wait )
		{
			var q = quality == ResamplerQuality.SincHigh ? 1 : 0;
			var ready = true;
			for ( var b = 0; b <= Bucket( maxStep ); b++ )
			{
				Build( q, b, wait );
				ready &= Volatile.Read( ref _tables[q, b] ) is not null;
			}
			return ready;
		}

		internal static void Clear()
		{
			for ( var q = 0; q < 2; q++ )
				for ( var b = 0; b < Buckets.Length; b++ )
				{
					Volatile.Write( ref _tables[q, b], null );
					Volatile.Write( ref _building[q, b], 0 );
				}
		}

		static double BesselI0( double x )
		{
			double sum = 1, term = 1;
			var y = x * x / 4;
			for ( var k = 1; k < 50; k++ )
			{
				term *= y / (k * k);
				sum += term;
				if ( term < sum * 1e-12 ) break;
			}
			return sum;
		}
	}
}

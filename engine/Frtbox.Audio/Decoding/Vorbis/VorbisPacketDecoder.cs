namespace Frtbox.Audio.Decoding;

// End-of-packet follows the specification: before the window flags it drops the packet (§4.3.1), during floor decode it
// zeroes the block (§4.3.2), during residue decode it ends the residue there (§8.6.2). Overlap-add uses the block sizes
// actually decoded, as the reference decoder does, so a block after a hole or a seek still overlaps consistently.
internal sealed class VorbisPacketDecoder
{
	// floor1_inverse_dB_table (§10.1) through the reference's own constant, to 8 significant digits as the specification prints it.
	static readonly float[] InverseDb = BuildInverseDb();

	readonly VorbisSetup _setup;
	readonly int _channels;
	readonly float[][] _spectrum;
	readonly float[][] _previous;
	readonly float[][] _pcm;
	int _previousSize;  // 0 when nothing overlaps (start, reset)

	readonly float[] _u, _left, _re, _im;
	readonly int[][] _floorY;
	readonly bool[][] _floorStep;
	readonly float[][] _floorCoefficients;
	readonly ulong[] _floorAmplitude;
	readonly bool[] _floorUsed, _noResidue;
	readonly float[][] _bundle;
	readonly bool[] _bundleSkip;
	readonly int[] _classifications;
	readonly int[] _entries;
	readonly float[] _lsp;

	public VorbisPacketDecoder( VorbisSetup setup )
	{
		_setup = setup;
		_channels = setup.Channels;
		var half = setup.BlockSize1 / 2;
		_spectrum = Jagged<float>( _channels, half );
		_previous = Jagged<float>( _channels, half );
		_pcm = Jagged<float>( _channels, half );
		_u = new float[half];
		_left = new float[half];
		_re = new float[half / 2];
		_im = new float[half / 2];
		_floorY = Jagged<int>( _channels, VorbisFloor1.MaxValues );
		_floorStep = Jagged<bool>( _channels, VorbisFloor1.MaxValues );
		_floorCoefficients = Jagged<float>( _channels, Math.Max( 1, setup.MaxFloor0Order ) );
		_floorAmplitude = new ulong[_channels];
		_floorUsed = new bool[_channels];
		_noResidue = new bool[_channels];
		_bundle = new float[_channels][];
		_bundleSkip = new bool[_channels];
		_classifications = new int[setup.MaxClassifications];
		_entries = new int[half];
		_lsp = new float[Math.Max( 1, setup.MaxFloor0Order )];
	}

	static T[][] Jagged<T>( int count, int length )
	{
		var a = new T[count][];
		for ( var i = 0; i < count; i++ ) a[i] = new T[length];
		return a;
	}

	public VorbisSetup Setup => _setup;

	public float[][] Pcm => _pcm;

	// A quarter of its block and of the one before (§4.3.8), 0 for the first after a reset.
	public int Frames { get; private set; }

	public void Reset()
	{
		_previousSize = 0;
		Frames = 0;
	}

	public bool Decode( ReadOnlySpan<byte> packet )
	{
		var setup = _setup;
		var bits = new VorbisBits( packet );
		Frames = 0;
		if ( bits.ReadBit() ) return false;
		var mode = (int)bits.Read( setup.ModeBits );
		if ( bits.EndOfPacket || mode >= setup.ModeLong.Length ) return false;
		var longBlock = setup.ModeLong[mode];
		if ( longBlock )
		{
			bits.Read( 2 ); // window flags: the overlap follows the block sizes actually decoded
			if ( bits.EndOfPacket ) return false;
		}
		var n = longBlock ? setup.BlockSize1 : setup.BlockSize0;
		var half = n / 2;
		var mapping = setup.Mappings[setup.ModeMapping[mode]];

		for ( var c = 0; c < _channels; c++ ) _spectrum[c].AsSpan( 0, half ).Clear();

		var cut = false;
		for ( var c = 0; c < _channels; c++ )
		{
			var floor = setup.Floors[mapping.SubmapFloor[mapping.Mux[c]]];
			var used = floor is VorbisFloor1 f1 ? ReadFloor1( f1, c, ref bits ) : ReadFloor0( (VorbisFloor0)floor, c, ref bits );
			if ( bits.EndOfPacket ) { cut = true; break; }
			_floorUsed[c] = used;
			_noResidue[c] = !used;
		}

		if ( !cut )
		{
			for ( var s = 0; s < mapping.Magnitude.Length; s++ )
			{
				int m = mapping.Magnitude[s], a = mapping.Angle[s];
				if ( !_noResidue[m] || !_noResidue[a] ) _noResidue[m] = _noResidue[a] = false;
			}

			for ( var s = 0; s < mapping.Submaps; s++ )
			{
				var count = 0;
				for ( var c = 0; c < _channels; c++ )
				{
					if ( mapping.Mux[c] != s ) continue;
					_bundle[count] = _spectrum[c];
					_bundleSkip[count] = _noResidue[c];
					count++;
				}
				if ( count > 0 ) ReadResidue( setup.Residues[mapping.SubmapResidue[s]], count, half, ref bits );
			}

			for ( var s = mapping.Magnitude.Length - 1; s >= 0; s-- ) Decouple( _spectrum[mapping.Magnitude[s]], _spectrum[mapping.Angle[s]], half );

			for ( var c = 0; c < _channels; c++ )
			{
				var spectrum = _spectrum[c].AsSpan( 0, half );
				if ( !_floorUsed[c] ) { spectrum.Clear(); continue; }
				var floor = setup.Floors[mapping.SubmapFloor[mapping.Mux[c]]];
				if ( floor is VorbisFloor1 f1 ) RenderFloor1( f1, c, spectrum );
				else RenderFloor0( (VorbisFloor0)floor, c, spectrum, longBlock );
			}
		}
		else
		{
			for ( var c = 0; c < _channels; c++ ) _spectrum[c].AsSpan( 0, half ).Clear();
		}

		Overlap( n, longBlock ? setup.Mdct1 : setup.Mdct0 );
		return true;
	}

	static void Decouple( float[] magnitude, float[] angle, int half )
	{
		for ( var i = 0; i < half; i++ )
		{
			var m = magnitude[i];
			var a = angle[i];
			if ( m > 0 )
			{
				if ( a > 0 ) { angle[i] = m - a; }
				else { angle[i] = m; magnitude[i] = m + a; }
			}
			else
			{
				if ( a > 0 ) { angle[i] = m + a; }
				else { angle[i] = m; magnitude[i] = m - a; }
			}
		}
	}

	// Each block's right half is kept unwindowed until the next block says which slope it meets (§4.3.7, §4.3.8).
	void Overlap( int n, VorbisMdct mdct )
	{
		var setup = _setup;
		var half = n / 2;
		var quarter = half / 2;
		var previous = _previousSize;
		var frames = previous == 0 ? 0 : previous / 4 + n / 4;
		var shortest = Math.Min( previous, n );
		var slope = shortest == setup.BlockSize0 ? setup.Slope0 : setup.Slope1;
		var s = shortest / 2;

		for ( var c = 0; c < _channels; c++ )
		{
			var u = _u.AsSpan( 0, half );
			mdct.Dct4( _spectrum[c].AsSpan( 0, half ), u, _re, _im );

			// Left half of the block: y[t] = u[t + M/2] for t < M/2, −u[3M/2 − 1 − t] after (M = n/2).
			var left = _left.AsSpan( 0, half );
			for ( var t = 0; t < quarter; t++ ) left[t] = u[t + quarter];
			for ( var t = quarter; t < half; t++ ) left[t] = -u[half + quarter - 1 - t];

			if ( previous != 0 )
			{
				var r = _previous[c];
				var o = _pcm[c];
				if ( previous == n )
				{
					for ( var i = 0; i < s; i++ ) o[i] = r[i] * slope[s - 1 - i] + left[i] * slope[i];
				}
				else if ( previous > n )
				{
					var offset = previous / 4 - n / 4;
					r.AsSpan( 0, offset ).CopyTo( o );
					for ( var i = 0; i < s; i++ ) o[offset + i] = r[offset + i] * slope[s - 1 - i] + left[i] * slope[i];
				}
				else
				{
					var offset = n / 4 - previous / 4;
					for ( var i = 0; i < s; i++ ) o[i] = r[i] * slope[s - 1 - i] + left[offset + i] * slope[i];
					left.Slice( offset + s, frames - s ).CopyTo( o.AsSpan( s ) );
				}
			}

			// Right half, kept raw: y[M + j] = −u[M/2 − 1 − j] for j < M/2, −u[j − M/2] after.
			var keep = _previous[c];
			for ( var j = 0; j < quarter; j++ ) keep[j] = -u[quarter - 1 - j];
			for ( var j = quarter; j < half; j++ ) keep[j] = -u[j - quarter];
		}

		_previousSize = n;
		Frames = frames;
	}

	// ---- floor 1 (§7.2.3, §7.2.4) ----

	bool ReadFloor1( VorbisFloor1 f, int c, ref VorbisBits bits )
	{
		if ( !bits.ReadBit() ) return false;
		var books = _setup.Books;
		var y = _floorY[c];
		var range = f.Range;
		var yBits = VorbisCodebook.ILog( (uint)(range - 1) );
		y[0] = (int)bits.Read( yBits );
		y[1] = (int)bits.Read( yBits );
		var offset = 2;
		foreach ( var cls in f.PartitionClass )
		{
			var dimensions = f.ClassDimensions[cls];
			var subBits = f.ClassSubclasses[cls];
			var mask = (1 << subBits) - 1;
			var classValue = 0;
			if ( subBits > 0 )
			{
				classValue = books[f.ClassMasterbook[cls]].DecodeScalar( ref bits );
				if ( classValue < 0 ) return false;
			}
			for ( var d = 0; d < dimensions; d++ )
			{
				var book = f.SubclassBooks[cls][classValue & mask];
				classValue >>= subBits;
				if ( book < 0 ) { y[offset + d] = 0; continue; }
				var v = books[book].DecodeScalar( ref bits );
				if ( v < 0 ) return false;
				y[offset + d] = v;
			}
			offset += dimensions;
		}
		if ( bits.EndOfPacket ) return false;

		// Values stay within 15 bits as in the reference decoder, so a damaged packet can't overflow the arithmetic.
		var step = _floorStep[c];
		var x = f.X;
		step[0] = step[1] = true;
		for ( var i = 2; i < x.Length; i++ )
		{
			int low = f.Low[i], high = f.High[i];
			var predicted = RenderPoint( x[low], y[low], x[high], y[high], x[i] );
			var value = y[i];
			var highRoom = range - predicted;
			var lowRoom = predicted;
			var room = Math.Min( highRoom, lowRoom ) * 2;
			if ( value != 0 )
			{
				step[low] = step[high] = step[i] = true;
				int final;
				if ( value >= room ) final = highRoom > lowRoom ? value - lowRoom + predicted : predicted - value + highRoom - 1;
				else final = (value & 1) != 0 ? predicted - (value + 1) / 2 : predicted + value / 2;
				y[i] = final & 0x7FFF;
			}
			else
			{
				step[i] = false;
				y[i] = predicted;
			}
		}
		return true;
	}

	static int RenderPoint( int x0, int y0, int x1, int y1, int x )
	{
		var dy = y1 - y0;
		var adx = x1 - x0;
		var offset = Math.Abs( dy ) * (x - x0) / adx;
		return dy < 0 ? y0 - offset : y0 + offset;
	}

	void RenderFloor1( VorbisFloor1 f, int c, Span<float> spectrum )
	{
		var y = _floorY[c];
		var step = _floorStep[c];
		var multiplier = f.Multiplier;
		var n = spectrum.Length;
		int lx = 0, hx = 0;
		var ly = Math.Clamp( y[0] * multiplier, 0, 255 );
		var hy = ly;
		var sorted = f.Sorted;
		for ( var k = 1; k < sorted.Length; k++ )
		{
			var post = sorted[k];
			if ( !step[post] ) continue;
			hy = Math.Clamp( y[post] * multiplier, 0, 255 );
			hx = f.X[post];
			RenderLine( lx, ly, hx, hy, spectrum );
			lx = hx;
			ly = hy;
		}
		if ( hx < n )
		{
			var v = InverseDb[hy];
			for ( var i = hx; i < n; i++ ) spectrum[i] *= v;
		}
	}

	// render_line (§9.2.7), clipped to the spectrum.
	static void RenderLine( int x0, int y0, int x1, int y1, Span<float> spectrum )
	{
		var dy = y1 - y0;
		var adx = x1 - x0;
		var ady = Math.Abs( dy );
		var baseStep = dy / adx;
		var sy = dy < 0 ? baseStep - 1 : baseStep + 1;
		ady -= Math.Abs( baseStep ) * adx;
		var end = Math.Min( x1, spectrum.Length );
		var x = x0;
		var y = y0;
		var err = 0;
		if ( x < end ) spectrum[x] *= InverseDb[y];
		while ( ++x < end )
		{
			err += ady;
			if ( err >= adx ) { err -= adx; y += sy; }
			else y += baseStep;
			spectrum[x] *= InverseDb[y];
		}
	}

	static float[] BuildInverseDb()
	{
		var table = new float[256];
		for ( var i = 0; i < 256; i++ )
		{
			var v = Math.Exp( 0.11512925 * (i - 255) * 0.546875 );
			table[i] = (float)double.Parse( v.ToString( "G8", System.Globalization.CultureInfo.InvariantCulture ), System.Globalization.CultureInfo.InvariantCulture );
		}
		return table;
	}

	// ---- floor 0 (§6.2.2, §6.2.3) ----

	bool ReadFloor0( VorbisFloor0 f, int c, ref VorbisBits bits )
	{
		ulong amplitude = f.AmplitudeBits <= 32 ? bits.Read( f.AmplitudeBits ) : bits.Read( 32 ) | (ulong)bits.Read( f.AmplitudeBits - 32 ) << 32;
		if ( amplitude == 0 || bits.EndOfPacket ) return false;
		var number = (int)bits.Read( VorbisCodebook.ILog( (uint)f.Books.Length ) );
		if ( bits.EndOfPacket || number >= f.Books.Length ) return false;
		var book = _setup.Books[f.Books[number]];
		var values = book.Values!;
		var coefficients = _floorCoefficients[c];
		float last = 0;
		var count = 0;
		while ( count < f.Order )
		{
			if ( !book.DecodeVector( ref bits, out var at ) ) return false;
			for ( var d = 0; d < book.Dimensions && count < f.Order; d++ ) coefficients[count++] = values[at + d] + last;
			last = coefficients[count - 1];
		}
		_floorAmplitude[c] = amplitude;
		return true;
	}

	void RenderFloor0( VorbisFloor0 f, int c, Span<float> spectrum, bool longBlock )
	{
		var maximum = f.AmplitudeBits >= 64 ? ulong.MaxValue : (1UL << f.AmplitudeBits) - 1;
		var amplitude = (float)((double)_floorAmplitude[c] / maximum * f.AmplitudeOffset);
		Floor0Curve( spectrum, longBlock ? f.Map1 : f.Map0, f.BarkMapSize, _floorCoefficients[c].AsSpan( 0, f.Order ), amplitude, f.AmplitudeOffset, _lsp );
	}

	// The LSP curve (§6.2.3), in the reference decoder's arrangement of the specification's formula.
	internal static void Floor0Curve( Span<float> spectrum, int[] map, int barkMapSize, ReadOnlySpan<float> coefficients, float amplitude, int amplitudeOffset, float[] lsp )
	{
		var order = coefficients.Length;
		for ( var i = 0; i < order; i++ ) lsp[i] = 2f * MathF.Cos( coefficients[i] );
		var step = MathF.PI / barkMapSize;
		var n = spectrum.Length;
		var i0 = 0;
		while ( i0 < n )
		{
			var k = map[i0];
			float p = 0.5f, q = 0.5f;
			var w = 2f * MathF.Cos( step * k );
			int j;
			for ( j = 1; j < order; j += 2 )
			{
				q *= w - lsp[j - 1];
				p *= w - lsp[j];
			}
			if ( j == order )
			{
				q *= w - lsp[j - 1];
				p *= p * (4f - w * w);
				q *= q;
			}
			else
			{
				p *= p * (2f - w);
				q *= q * (2f + w);
			}
			var v = (float)Math.Exp( (amplitude / Math.Sqrt( p + q ) - amplitudeOffset) * 0.11512925 );
			if ( !float.IsFinite( v ) ) v = 0;
			spectrum[i0] *= v;
			while ( map[++i0] == k ) spectrum[i0] *= v;
		}
	}

	// ---- residue (§8.6.2 to §8.6.5) ----

	void ReadResidue( VorbisResidue r, int channels, int half, ref VorbisBits bits )
	{
		var interleaved = r.Type == 2;
		if ( interleaved )
		{
			var any = false;
			for ( var i = 0; i < channels; i++ ) any |= !_bundleSkip[i];
			if ( !any ) return;
		}
		var size = interleaved ? half * channels : half;
		var begin = Math.Min( r.Begin, size );
		var end = Math.Min( r.End, size );
		var partitionSize = r.PartitionSize;
		var partitions = (end - begin) / partitionSize;
		if ( partitions <= 0 ) return;

		var books = _setup.Books;
		var classbook = books[r.Classbook];
		var classwords = classbook.Dimensions;
		var classifications = r.Classifications;
		var combinations = 1;
		for ( var d = 0; d < classwords; d++ ) combinations *= classifications; // checked at setup to fit the classbook
		var vectors = interleaved ? 1 : channels;
		var stride = partitions + classwords;
		var cls = _classifications;

		for ( var pass = 0; pass < 8; pass++ )
		{
			var p = 0;
			while ( p < partitions )
			{
				if ( pass == 0 )
				{
					for ( var v = 0; v < vectors; v++ )
					{
						if ( !interleaved && _bundleSkip[v] ) continue;
						var temp = classbook.DecodeScalar( ref bits );
						if ( temp < 0 || temp >= combinations ) return;
						for ( var i = classwords - 1; i >= 0; i-- )
						{
							cls[v * stride + p + i] = temp % classifications;
							temp /= classifications;
						}
					}
				}
				for ( var i = 0; i < classwords && p < partitions; i++, p++ )
				{
					for ( var v = 0; v < vectors; v++ )
					{
						if ( !interleaved && _bundleSkip[v] ) continue;
						var book = r.Books[cls[v * stride + p] * 8 + pass];
						if ( book < 0 ) continue;
						var offset = begin + p * partitionSize;
						var ok = r.Type switch
						{
							0 => Partition0( books[book], _bundle[v], offset, partitionSize, ref bits ),
							1 => Partition1( books[book], _bundle[v], offset, partitionSize, ref bits ),
							_ => Partition2( books[book], channels, offset, partitionSize, ref bits ),
						};
						if ( !ok ) return;
					}
				}
			}
		}
	}

	// Added only once all its codewords have been read, as the reference decoder does.
	bool Partition0( VorbisCodebook book, float[] vector, int offset, int size, ref VorbisBits bits )
	{
		if ( book.UsedEntries == 0 ) return true;
		var dimensions = book.Dimensions;
		var step = size / dimensions;
		var entries = _entries;
		for ( var i = 0; i < step; i++ )
		{
			if ( !book.DecodeVector( ref bits, out entries[i] ) ) return false;
		}
		var values = book.Values!;
		for ( var i = 0; i < step; i++ )
			for ( var d = 0; d < dimensions; d++ ) vector[offset + i + d * step] += values[entries[i] + d];
		return true;
	}

	static bool Partition1( VorbisCodebook book, float[] vector, int offset, int size, ref VorbisBits bits )
	{
		if ( book.UsedEntries == 0 ) return true;
		var dimensions = book.Dimensions;
		var values = book.Values!;
		var i = 0;
		while ( i < size )
		{
			if ( !book.DecodeVector( ref bits, out var at ) ) return false;
			var take = Math.Min( dimensions, size - i );
			var dst = vector.AsSpan( offset + i, take );
			var src = values.AsSpan( at, take );
			for ( var d = 0; d < take; d++ ) dst[d] += src[d];
			i += take;
		}
		return true;
	}

	bool Partition2( VorbisCodebook book, int channels, int offset, int size, ref VorbisBits bits )
	{
		if ( book.UsedEntries == 0 ) return true;
		var dimensions = book.Dimensions;
		var values = book.Values!;
		var channel = offset % channels;
		var position = offset / channels;
		var bundle = _bundle;
		var i = 0;
		while ( i < size )
		{
			if ( !book.DecodeVector( ref bits, out var at ) ) return false;
			var take = Math.Min( dimensions, size - i );
			for ( var d = 0; d < take; d++ )
			{
				bundle[channel][position] += values[at + d];
				if ( ++channel == channels ) { channel = 0; position++; }
			}
			i += take;
		}
		return true;
	}
}

namespace Frtbox.Audio.Decoding;

internal abstract class VorbisFloor;

internal sealed class VorbisFloor0 : VorbisFloor
{
	public int Order, Rate, BarkMapSize, AmplitudeBits, AmplitudeOffset;
	public int[] Books = [];
	// n/2 entries and a −1 sentinel.
	public int[] Map0 = [], Map1 = [];
}

internal sealed class VorbisFloor1 : VorbisFloor
{
	public const int MaxValues = 65;
	public int[] PartitionClass = [];
	public int[] ClassDimensions = [], ClassSubclasses = [], ClassMasterbook = [];
	public int[][] SubclassBooks = [];
	public int Multiplier;
	public int[] X = [];
	// §9.2.4, §9.2.5; index 0 and 1 unused.
	public int[] Sorted = [], Low = [], High = [];
	public int Range => Multiplier switch { 1 => 256, 2 => 128, 3 => 86, _ => 64 };
}

// Cascade books are −1 where a class has none for a pass.
internal sealed class VorbisResidue
{
	public int Type, Begin, End, PartitionSize, Classifications, Classbook;
	public int[] Books = []; // [classification * 8 + pass]
}

internal sealed class VorbisMapping
{
	public int[] Magnitude = [], Angle = [];
	public int[] Mux = [];
	public int[] SubmapFloor = [], SubmapResidue = [];
	public int Submaps => SubmapFloor.Length;
}

// Anything a conforming stream can't contain is rejected here, so a decoder never meets it.
internal sealed class VorbisSetup
{
	public int Channels { get; private init; }
	public int SampleRate { get; private init; }
	public int BlockSize0 { get; private init; }
	public int BlockSize1 { get; private init; }

	public VorbisCodebook[] Books { get; private init; } = [];
	public VorbisFloor[] Floors { get; private init; } = [];
	public VorbisResidue[] Residues { get; private init; } = [];
	public VorbisMapping[] Mappings { get; private init; } = [];
	public bool[] ModeLong { get; private init; } = [];
	public int[] ModeMapping { get; private init; } = [];
	public int ModeBits { get; private init; }

	public VorbisMdct Mdct0 { get; private init; } = null!;
	public VorbisMdct Mdct1 { get; private init; } = null!;

	// §4.3.1; overlaps use the smaller block's.
	public float[] Slope0 { get; private init; } = [];
	public float[] Slope1 { get; private init; } = [];

	public int MaxClassifications { get; private init; }

	public int MaxFloor0Order { get; private init; }

	// A decode can't read more (every codeword is at most 32 bits): longer packets are cut there.
	public int MaxPacketBytes { get; private init; }

	public static VorbisSetup Parse( ReadOnlySpan<byte> identification, ReadOnlySpan<byte> setup, VorbisBudget budget )
	{
		var id = identification;
		if ( id.Length < 30 || id[0] != 1 || !id.Slice( 1, 6 ).SequenceEqual( "vorbis"u8 ) ) throw new AudioFormatException( "Vorbis identification header missing" );
		if ( BitConverter.ToUInt32( id[7..] ) != 0 ) throw new AudioFormatException( "Unsupported Vorbis version" );
		int channels = id[11];
		var rate = BitConverter.ToUInt32( id[12..] );
		var b0 = id[28] & 0xF;
		var b1 = id[28] >> 4;
		if ( channels == 0 ) throw new AudioFormatException( "Vorbis declares no channels" );
		if ( rate is < AudioDecoders.MinSampleRate or > AudioDecoders.MaxSampleRate ) throw new AudioFormatException( $"Vorbis sample rate {rate} Hz is out of range" );
		if ( b0 is < 6 or > 13 || b1 is < 6 or > 13 || b0 > b1 ) throw new AudioFormatException( "Invalid Vorbis block sizes" );
		if ( (id[29] & 1) == 0 ) throw new AudioFormatException( "Vorbis identification header not framed" );

		if ( setup.Length < 7 || setup[0] != 5 || !setup.Slice( 1, 6 ).SequenceEqual( "vorbis"u8 ) ) throw new AudioFormatException( "Vorbis setup header missing" );
		var bits = new VorbisBits( setup[7..] );
		var blockSize0 = 1 << b0;
		var blockSize1 = 1 << b1;

		var books = new VorbisCodebook[bits.Read( 8 ) + 1];
		for ( var i = 0; i < books.Length; i++ ) books[i] = VorbisCodebook.Read( ref bits, budget );

		var transforms = (int)bits.Read( 6 ) + 1;
		for ( var i = 0; i < transforms; i++ )
			if ( bits.Read( 16 ) != 0 ) throw new AudioFormatException( "Invalid Vorbis time transform" );

		var floors = new VorbisFloor[bits.Read( 6 ) + 1];
		var maxOrder = 0;
		for ( var i = 0; i < floors.Length; i++ )
		{
			var type = bits.Read( 16 );
			floors[i] = type switch
			{
				0 => ReadFloor0( ref bits, books, blockSize0, blockSize1 ),
				1 => ReadFloor1( ref bits, books ),
				_ => throw new AudioFormatException( $"Invalid Vorbis floor type {type}" ),
			};
			if ( floors[i] is VorbisFloor0 f0 ) maxOrder = Math.Max( maxOrder, f0.Order );
		}

		var residues = new VorbisResidue[bits.Read( 6 ) + 1];
		for ( var i = 0; i < residues.Length; i++ ) residues[i] = ReadResidue( ref bits, books );

		var mappings = new VorbisMapping[bits.Read( 6 ) + 1];
		for ( var i = 0; i < mappings.Length; i++ ) mappings[i] = ReadMapping( ref bits, channels, floors.Length, residues.Length );

		var modeCount = (int)bits.Read( 6 ) + 1;
		var modeLong = new bool[modeCount];
		var modeMapping = new int[modeCount];
		for ( var i = 0; i < modeCount; i++ )
		{
			modeLong[i] = bits.ReadBit();
			if ( bits.Read( 16 ) != 0 || bits.Read( 16 ) != 0 ) throw new AudioFormatException( "Invalid Vorbis mode" );
			modeMapping[i] = (int)bits.Read( 8 );
			if ( modeMapping[i] >= mappings.Length ) throw new AudioFormatException( "Invalid Vorbis mode mapping" );
		}
		if ( !bits.ReadBit() || bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header not framed" );

		// Residue classifications held per packet: for each residue the partitions of its widest vector (all of a
		// submap's channels for type 2), rounded up to whole classwords, for every channel.
		var maxClassifications = 0;
		foreach ( var r in residues )
		{
			var size = r.Type == 2 ? (long)blockSize1 / 2 * channels : blockSize1 / 2;
			var span = Math.Max( 0, Math.Min( r.End, size ) - Math.Min( r.Begin, size ) );
			var partitions = span / r.PartitionSize + books[r.Classbook].Dimensions;
			maxClassifications = (int)Math.Max( maxClassifications, partitions * (r.Type == 2 ? 1 : channels) );
		}

		var mdct0 = new VorbisMdct( blockSize0 );
		var mdct1 = blockSize1 == blockSize0 ? mdct0 : new VorbisMdct( blockSize1 );
		var slope0 = Slope( blockSize0 );
		return new VorbisSetup
		{
			Channels = channels,
			SampleRate = (int)rate,
			BlockSize0 = blockSize0,
			BlockSize1 = blockSize1,
			Books = books,
			Floors = floors,
			Residues = residues,
			Mappings = mappings,
			ModeLong = modeLong,
			ModeMapping = modeMapping,
			ModeBits = VorbisCodebook.ILog( (uint)(modeCount - 1) ),
			Mdct0 = mdct0,
			Mdct1 = mdct1,
			Slope0 = slope0,
			Slope1 = blockSize1 == blockSize0 ? slope0 : Slope( blockSize1 ),
			MaxClassifications = maxClassifications,
			MaxFloor0Order = maxOrder,
			// Floors: at most 31 class and 63 post codewords (floor 1), or the order plus a book number (floor 0), per
			// channel. Residue: a classword per partition and up to 8 passes of at most one codeword per value. Every
			// codeword ≤ 32 bits.
			MaxPacketBytes = (int)Math.Min( int.MaxValue, 64 + (long)channels * (4 * (VorbisFloor1.MaxValues + 40 + maxOrder) + 4L * 9 * blockSize1 / 2) ),
		};
	}

	// sin(π/2 · sin²((i + ½)/(n/2) · π/2)) for i < n/2: the rising half of the Vorbis window.
	static float[] Slope( int blockSize )
	{
		var half = blockSize / 2;
		var w = new float[half];
		for ( var i = 0; i < half; i++ )
		{
			var s = Math.Sin( (i + 0.5) / half * Math.PI / 2 );
			w[i] = (float)Math.Sin( Math.PI / 2 * s * s );
		}
		return w;
	}

	static int Book( uint number, VorbisCodebook[] books )
	{
		if ( number >= books.Length ) throw new AudioFormatException( "Vorbis header names a codebook that isn't there" );
		return (int)number;
	}

	static VorbisFloor0 ReadFloor0( ref VorbisBits bits, VorbisCodebook[] books, int blockSize0, int blockSize1 )
	{
		var f = new VorbisFloor0
		{
			Order = (int)bits.Read( 8 ),
			Rate = (int)bits.Read( 16 ),
			BarkMapSize = (int)bits.Read( 16 ),
			AmplitudeBits = (int)bits.Read( 6 ),
			AmplitudeOffset = (int)bits.Read( 8 ),
		};
		var count = (int)bits.Read( 4 ) + 1;
		f.Books = new int[count];
		for ( var i = 0; i < count; i++ )
		{
			f.Books[i] = Book( bits.Read( 8 ), books );
			if ( books[f.Books[i]].Values is null ) throw new AudioFormatException( "Vorbis floor 0 book has no vectors" );
		}
		if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );
		if ( f.Order == 0 || f.Rate == 0 || f.BarkMapSize == 0 || f.AmplitudeBits == 0 ) throw new AudioFormatException( "Invalid Vorbis floor 0" );
		f.Map0 = BarkMap( f, blockSize0 / 2 );
		f.Map1 = blockSize1 == blockSize0 ? f.Map0 : BarkMap( f, blockSize1 / 2 );
		return f;
	}

	// §6.2.3, in the reference decoder's single precision.
	static int[] BarkMap( VorbisFloor0 f, int n )
	{
		static double Bark( float x ) => 13.1f * Math.Atan( 0.00074f * x ) + 2.24f * Math.Atan( x * x * 1.85e-8f ) + 1e-4f * x;
		var map = new int[n + 1];
		var scale = (float)(f.BarkMapSize / Bark( f.Rate / 2f ));
		for ( var i = 0; i < n; i++ )
		{
			var v = (int)Math.Floor( Bark( f.Rate / 2f / n * i ) * scale );
			map[i] = Math.Min( v, f.BarkMapSize - 1 );
		}
		map[n] = -1;
		return map;
	}

	static VorbisFloor1 ReadFloor1( ref VorbisBits bits, VorbisCodebook[] books )
	{
		var f = new VorbisFloor1();
		var partitions = (int)bits.Read( 5 );
		f.PartitionClass = new int[partitions];
		var maxClass = -1;
		for ( var i = 0; i < partitions; i++ ) maxClass = Math.Max( maxClass, f.PartitionClass[i] = (int)bits.Read( 4 ) );
		var classes = maxClass + 1;
		f.ClassDimensions = new int[classes];
		f.ClassSubclasses = new int[classes];
		f.ClassMasterbook = new int[classes];
		f.SubclassBooks = new int[classes][];
		for ( var c = 0; c < classes; c++ )
		{
			f.ClassDimensions[c] = (int)bits.Read( 3 ) + 1;
			f.ClassSubclasses[c] = (int)bits.Read( 2 );
			f.ClassMasterbook[c] = f.ClassSubclasses[c] != 0 ? Book( bits.Read( 8 ), books ) : -1;
			f.SubclassBooks[c] = new int[1 << f.ClassSubclasses[c]];
			for ( var s = 0; s < f.SubclassBooks[c].Length; s++ )
			{
				var book = (int)bits.Read( 8 ) - 1;
				f.SubclassBooks[c][s] = book < 0 ? -1 : Book( (uint)book, books );
			}
		}
		f.Multiplier = (int)bits.Read( 2 ) + 1;
		var rangeBits = (int)bits.Read( 4 );
		var x = new List<int> { 0, 1 << rangeBits };
		foreach ( var c in f.PartitionClass )
		{
			if ( x.Count + f.ClassDimensions[c] > VorbisFloor1.MaxValues ) throw new AudioFormatException( "Vorbis floor 1 has more than 65 posts" );
			for ( var d = 0; d < f.ClassDimensions[c]; d++ ) x.Add( (int)bits.Read( rangeBits ) );
		}
		if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );
		f.X = x.ToArray();

		var values = f.X.Length;
		f.Sorted = Enumerable.Range( 0, values ).OrderBy( i => f.X[i] ).ToArray();
		for ( var i = 1; i < values; i++ )
			if ( f.X[f.Sorted[i]] == f.X[f.Sorted[i - 1]] ) throw new AudioFormatException( "Vorbis floor 1 repeats a post" );
		f.Low = new int[values];
		f.High = new int[values];
		for ( var i = 2; i < values; i++ )
		{
			int low = 0, high = 1;
			for ( var j = 0; j < i; j++ )
			{
				if ( f.X[j] < f.X[i] && f.X[j] > f.X[low] ) low = j;
				if ( f.X[j] > f.X[i] && f.X[j] < f.X[high] ) high = j;
			}
			f.Low[i] = low;
			f.High[i] = high;
		}
		return f;
	}

	static VorbisResidue ReadResidue( ref VorbisBits bits, VorbisCodebook[] books )
	{
		var r = new VorbisResidue { Type = (int)bits.Read( 16 ) };
		if ( r.Type > 2 ) throw new AudioFormatException( "Invalid Vorbis residue type" );
		r.Begin = (int)bits.Read( 24 );
		r.End = (int)bits.Read( 24 );
		r.PartitionSize = (int)bits.Read( 24 ) + 1;
		r.Classifications = (int)bits.Read( 6 ) + 1;
		r.Classbook = Book( bits.Read( 8 ), books );
		if ( r.End < r.Begin ) throw new AudioFormatException( "Vorbis residue ends before it begins" );

		var cascade = new int[r.Classifications];
		for ( var c = 0; c < r.Classifications; c++ )
		{
			var low = (int)bits.Read( 3 );
			var high = bits.ReadBit() ? (int)bits.Read( 5 ) : 0;
			cascade[c] = high * 8 + low;
		}
		r.Books = new int[r.Classifications * 8];
		for ( var c = 0; c < r.Classifications; c++ )
			for ( var pass = 0; pass < 8; pass++ )
			{
				var book = -1;
				if ( (cascade[c] & (1 << pass)) != 0 )
				{
					book = Book( bits.Read( 8 ), books );
					if ( books[book].Values is null ) throw new AudioFormatException( "Vorbis residue book has no vectors" );
				}
				r.Books[c * 8 + pass] = book;
			}
		if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );

		// A classword packs Dimensions classifications as base-Classifications digits: the classbook must have an entry
		// for every combination it can be asked for, or the stream is out of spec (and the digits would run over).
		var classbook = books[r.Classbook];
		long combinations = 1;
		for ( var d = 0; d < classbook.Dimensions; d++ )
		{
			combinations *= r.Classifications;
			if ( combinations > classbook.Entries ) throw new AudioFormatException( "Vorbis residue classbook is too small" );
		}
		return r;
	}

	static VorbisMapping ReadMapping( ref VorbisBits bits, int channels, int floors, int residues )
	{
		if ( bits.Read( 16 ) != 0 ) throw new AudioFormatException( "Invalid Vorbis mapping type" );
		var m = new VorbisMapping();
		var submaps = bits.ReadBit() ? (int)bits.Read( 4 ) + 1 : 1;
		if ( bits.ReadBit() )
		{
			var steps = (int)bits.Read( 8 ) + 1;
			var width = VorbisCodebook.ILog( (uint)(channels - 1) );
			m.Magnitude = new int[steps];
			m.Angle = new int[steps];
			for ( var s = 0; s < steps; s++ )
			{
				m.Magnitude[s] = (int)bits.Read( width );
				m.Angle[s] = (int)bits.Read( width );
				if ( m.Magnitude[s] == m.Angle[s] || m.Magnitude[s] >= channels || m.Angle[s] >= channels ) throw new AudioFormatException( "Invalid Vorbis channel coupling" );
			}
		}
		if ( bits.Read( 2 ) != 0 ) throw new AudioFormatException( "Vorbis mapping reserved bits set" );
		m.Mux = new int[channels];
		if ( submaps > 1 )
			for ( var c = 0; c < channels; c++ )
				if ( (m.Mux[c] = (int)bits.Read( 4 )) >= submaps ) throw new AudioFormatException( "Invalid Vorbis submap" );
		m.SubmapFloor = new int[submaps];
		m.SubmapResidue = new int[submaps];
		for ( var s = 0; s < submaps; s++ )
		{
			bits.Read( 8 ); // unused time configuration
			if ( (m.SubmapFloor[s] = (int)bits.Read( 8 )) >= floors ) throw new AudioFormatException( "Invalid Vorbis floor number" );
			if ( (m.SubmapResidue[s] = (int)bits.Read( 8 )) >= residues ) throw new AudioFormatException( "Invalid Vorbis residue number" );
		}
		if ( bits.EndOfPacket ) throw new AudioFormatException( "Vorbis setup header truncated" );
		return m;
	}

	// 0 when decoding would drop the packet. Frames are counted from this alone.
	public int PacketBlockSize( ReadOnlySpan<byte> packet )
	{
		var bits = new VorbisBits( packet );
		if ( bits.ReadBit() ) return 0;
		var mode = (int)bits.Read( ModeBits );
		if ( bits.EndOfPacket || mode >= ModeLong.Length ) return 0;
		if ( !ModeLong[mode] ) return BlockSize0;
		bits.Read( 2 );
		return bits.EndOfPacket ? 0 : BlockSize1;
	}
}

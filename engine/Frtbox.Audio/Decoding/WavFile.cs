using System.Buffers.Binary;

namespace Frtbox.Audio.Decoding;

// Forgiving the way sound editors' output needs: a chunk running past the end of the file is cut to what is there, a
// missing pad byte is tolerated, and a trailing partial frame is dropped.
public sealed class WavFile
{
	public const ushort FormatPcm = 1;
	public const ushort FormatMsAdpcm = 2;
	public const ushort FormatFloat = 3;
	public const ushort FormatALaw = 6;
	public const ushort FormatMuLaw = 7;
	public const ushort FormatImaAdpcm = 0x11;
	public const ushort FormatExtensible = 0xFFFE;

	public ushort FormatTag { get; private init; }
	public int Channels { get; private init; }
	public int SampleRate { get; private init; }
	public int BitsPerSample { get; private init; }
	public int BlockAlign { get; private init; }

	public int FramesPerBlock { get; private init; } = 1;

	public SourceEncoding Encoding { get; private init; }
	public ReadOnlyMemory<byte> Data { get; private init; }
	public long FrameCount { get; private init; }

	internal short[] AdpcmCoefficients { get; private init; } = [];

	public IReadOnlyList<CuePoint> Cues { get; private init; } = [];
	// As data only: s&box doesn't loop on them.
	public IReadOnlyList<SamplerLoop> SamplerLoops { get; private init; } = [];

	// -1 when the file declares no loop.
	public long LoopStart { get; private init; } = -1;

	// Exclusive, or 0 when the loop runs to the end of the sound.
	public long LoopEnd { get; private init; }

	public double Duration => SampleRate > 0 ? (double)FrameCount / SampleRate : 0;

	static bool IsChunkId( ReadOnlySpan<byte> id )
	{
		foreach ( var b in id )
			if ( b is < 0x20 or > 0x7E ) return false;
		return true;
	}

	public static bool IsWav( ReadOnlySpan<byte> data ) =>
		data.Length >= 12 && (data[..4].SequenceEqual( "RIFF"u8 ) || data[..4].SequenceEqual( "RF64"u8 )) && data.Slice( 8, 4 ).SequenceEqual( "WAVE"u8 );

	public static WavFile Parse( ReadOnlyMemory<byte> file )
	{
		var data = file.Span;
		if ( !IsWav( data ) ) throw new AudioFormatException( "Not a RIFF WAVE file" );
		var rf64 = data[..4].SequenceEqual( "RF64"u8 );

		ReadOnlyMemory<byte> fmt = default, payload = default;
		long ds64DataSize = -1;
		uint? factFrames = null;
		var cues = new List<(uint Id, long Offset)>();
		var labels = new Dictionary<uint, string>();
		var regions = new Dictionary<uint, (long Length, bool Mark)>();
		var loops = new List<SamplerLoop>();
		var cueSeen = false;
		int cueChunk = -1, listChunk = -1;
		var dataSeen = false;

		var pos = 12;
		while ( pos + 8 <= data.Length )
		{
			var id = data.Slice( pos, 4 );
			if ( id.SequenceEqual( "cue "u8 ) && cueChunk < 0 ) cueChunk = pos;
			else if ( id.SequenceEqual( "LIST"u8 ) && cueChunk >= 0 && listChunk < 0 ) listChunk = pos;
			long size = BinaryPrimitives.ReadUInt32LittleEndian( data[(pos + 4)..] );
			var start = pos + 8;
			if ( rf64 && id.SequenceEqual( "data"u8 ) && size == uint.MaxValue && ds64DataSize >= 0 ) size = ds64DataSize;
			var available = Math.Min( size, data.Length - start );
			var body = file.Slice( start, (int)available );

			if ( id.SequenceEqual( "fmt "u8 ) ) fmt = body;
			else if ( id.SequenceEqual( "data"u8 ) ) { payload = body; dataSeen = true; }
			else if ( id.SequenceEqual( "ds64"u8 ) && available >= 16 ) ds64DataSize = (long)BinaryPrimitives.ReadUInt64LittleEndian( body.Span[8..] );
			else if ( id.SequenceEqual( "fact"u8 ) && available >= 4 ) factFrames = BinaryPrimitives.ReadUInt32LittleEndian( body.Span );
			else if ( id.SequenceEqual( "cue "u8 ) && !cueSeen ) { ReadCues( body.Span, cues ); cueSeen = true; }
			else if ( id.SequenceEqual( "smpl"u8 ) ) ReadSampler( body.Span, loops );
			else if ( id.SequenceEqual( "LIST"u8 ) && available >= 4 && body.Span[..4].SequenceEqual( "adtl"u8 ) ) ReadAdtl( body.Span[4..], labels, regions );

			var next = start + size + (size & 1);
			// Some writers leave out the pad byte after an odd-sized chunk: take the next chunk where its id actually is.
			if ( (size & 1) != 0 && next + 4 <= data.Length && !IsChunkId( data.Slice( (int)next, 4 ) ) && IsChunkId( data.Slice( (int)next - 1, 4 ) ) ) next--;
			if ( next > data.Length ) break;
			pos = (int)next;
		}

		if ( fmt.Length < 16 ) throw new AudioFormatException( "WAV has no format chunk" );
		if ( !dataSeen ) throw new AudioFormatException( "WAV has no data chunk" );

		var f = fmt.Span;
		var tag = BinaryPrimitives.ReadUInt16LittleEndian( f );
		var channels = BinaryPrimitives.ReadUInt16LittleEndian( f[2..] );
		var rate = (int)BinaryPrimitives.ReadUInt32LittleEndian( f[4..] );
		var blockAlign = BinaryPrimitives.ReadUInt16LittleEndian( f[12..] );
		var bits = BinaryPrimitives.ReadUInt16LittleEndian( f[14..] );
		if ( channels == 0 || rate <= 0 ) throw new AudioFormatException( "WAV declares no channels or no sample rate" );
		if ( channels > AudioDecoders.MaxChannels ) throw new AudioFormatException( $"WAV declares {channels} channels" );
		if ( rate is < AudioDecoders.MinSampleRate or > AudioDecoders.MaxSampleRate ) throw new AudioFormatException( $"WAV sample rate {rate} Hz is out of range" );

		var effective = tag;
		if ( tag == FormatExtensible )
		{
			if ( f.Length < 40 ) throw new AudioFormatException( "WAVE_FORMAT_EXTENSIBLE chunk too short" );
			effective = BinaryPrimitives.ReadUInt16LittleEndian( f[24..] );
		}

		var framesPerBlock = 1;
		short[] coefficients = [];
		SourceEncoding encoding;
		long frames;

		switch ( effective )
		{
			case FormatPcm:
				encoding = bits switch
				{
					8 => SourceEncoding.Pcm8,
					16 => SourceEncoding.Pcm16,
					24 => SourceEncoding.Pcm24,
					32 => SourceEncoding.Pcm32,
					_ => throw new AudioFormatException( $"Unsupported PCM bit depth {bits}" ),
				};
				frames = payload.Length / (channels * (bits / 8));
				break;
			case FormatFloat:
				encoding = bits switch
				{
					32 => SourceEncoding.Float32,
					64 => SourceEncoding.Float64,
					_ => throw new AudioFormatException( $"Unsupported float bit depth {bits}" ),
				};
				frames = payload.Length / (channels * (bits / 8));
				break;
			case FormatALaw:
			case FormatMuLaw:
				encoding = effective == FormatALaw ? SourceEncoding.ALaw : SourceEncoding.MuLaw;
				bits = 8;
				frames = payload.Length / channels;
				break;
			case FormatMsAdpcm:
			case FormatImaAdpcm:
				{
					if ( blockAlign == 0 ) throw new AudioFormatException( "ADPCM WAV has no block size" );
					var ms = effective == FormatMsAdpcm;
					// The block decoders keep per-channel state on the stack.
					if ( channels > 8 ) throw new AudioFormatException( "ADPCM WAV with more than 8 channels" );
					encoding = ms ? SourceEncoding.MsAdpcm : SourceEncoding.ImaAdpcm;
					var header = (ms ? 7 : 4) * channels;
					if ( blockAlign <= header ) throw new AudioFormatException( "ADPCM block smaller than its header" );
					var computed = ms ? (blockAlign - header) * 2 / channels + 2 : (blockAlign - header) * 2 / channels + 1;
					framesPerBlock = computed;
					if ( f.Length >= 20 )
					{
						var declared = BinaryPrimitives.ReadUInt16LittleEndian( f[18..] );
						if ( declared > 0 && declared <= computed ) framesPerBlock = declared;
					}

					if ( ms )
					{
						coefficients = StandardMsCoefficients;
						if ( f.Length >= 22 )
						{
							var count = BinaryPrimitives.ReadUInt16LittleEndian( f[20..] );
							if ( count > 0 && f.Length >= 22 + count * 4 )
							{
								coefficients = new short[count * 2];
								for ( var i = 0; i < coefficients.Length; i++ ) coefficients[i] = BinaryPrimitives.ReadInt16LittleEndian( f[(22 + i * 2)..] );
							}
						}
					}

					var blocks = payload.Length / blockAlign;
					var tail = payload.Length % blockAlign;
					frames = (long)blocks * framesPerBlock + (tail > header ? (ms ? (tail - header) * 2 / channels + 2 : (tail - header) * 2 / channels + 1) : 0);
					// The fact chunk trims the last block's padding. Some writers get it wrong (libsndfile writes the padded
					// length divided by the channel count), so only a figure that lands inside the last block, and isn't that
					// one, is believed: when in doubt, play the padding rather than cut audio.
					if ( factFrames is { } fact && fact <= frames && fact > frames - framesPerBlock && (channels == 1 || fact != frames / channels) ) frames = fact;
					bits = 16;
					break;
				}
			default:
				throw new AudioFormatException( $"Unsupported WAV format 0x{effective:x4}" );
		}

		var cuePoints = cues.Select( c => new CuePoint( c.Id, c.Offset, labels.GetValueOrDefault( c.Id ), regions.TryGetValue( c.Id, out var r ) ? r.Length : 0 ) ).ToList();

		var (loopStart, loopEnd) = EngineLoop( data, cueChunk, listChunk );
		if ( loopStart >= frames ) { loopStart = -1; loopEnd = 0; }
		if ( loopEnd > frames || (loopEnd != 0 && loopEnd <= loopStart) ) loopEnd = 0;

		return new WavFile
		{
			FormatTag = effective,
			Channels = channels,
			SampleRate = rate,
			BitsPerSample = bits,
			BlockAlign = blockAlign,
			FramesPerBlock = framesPerBlock,
			Encoding = encoding,
			Data = payload,
			FrameCount = frames,
			AdpcmCoefficients = coefficients,
			Cues = cuePoints,
			SamplerLoops = loops,
			LoopStart = loopStart,
			LoopEnd = loopEnd,
		};
	}

	// As s&box reads it (Sandbox.SoundData.ReadLoop), positionally: the first cue point starts it, a "mark" ltxt in the first
	// LIST after "cue " ends it. Cue ids aren't matched, and smpl loops aren't used (a .meta loop covers those files).
	static (long Start, long End) EngineLoop( ReadOnlySpan<byte> data, int cueChunk, int listChunk )
	{
		if ( cueChunk < 0 || cueChunk + 36 > data.Length ) return (-1, 0);
		long start = BinaryPrimitives.ReadInt32LittleEndian( data[(cueChunk + 32)..] );
		if ( start < 0 ) return (-1, 0);
		if ( listChunk < 0 || listChunk + 32 > data.Length || !data.Slice( listChunk + 28, 4 ).SequenceEqual( "mark"u8 ) ) return (start, 0);
		return (start, start + BinaryPrimitives.ReadInt32LittleEndian( data[(listChunk + 24)..] ));
	}

	static void ReadCues( ReadOnlySpan<byte> body, List<(uint, long)> cues )
	{
		if ( body.Length < 4 ) return;
		var count = BinaryPrimitives.ReadUInt32LittleEndian( body );
		for ( var i = 0; i < count && 4 + (i + 1) * 24 <= body.Length; i++ )
		{
			var p = body.Slice( 4 + i * 24, 24 );
			cues.Add( (BinaryPrimitives.ReadUInt32LittleEndian( p ), BinaryPrimitives.ReadUInt32LittleEndian( p[20..] )) );
		}
	}

	static void ReadSampler( ReadOnlySpan<byte> body, List<SamplerLoop> loops )
	{
		if ( body.Length < 36 ) return;
		var count = BinaryPrimitives.ReadUInt32LittleEndian( body[28..] );
		for ( var i = 0; i < count && 36 + (i + 1) * 24 <= body.Length; i++ )
		{
			var l = body.Slice( 36 + i * 24, 24 );
			var start = BinaryPrimitives.ReadUInt32LittleEndian( l[8..] );
			var end = BinaryPrimitives.ReadUInt32LittleEndian( l[12..] );
			if ( end < start ) continue;
			// smpl's end is the last sample played, inclusive.
			loops.Add( new SamplerLoop( BinaryPrimitives.ReadUInt32LittleEndian( l ), (int)BinaryPrimitives.ReadUInt32LittleEndian( l[4..] ), start, (long)end + 1, (int)BinaryPrimitives.ReadUInt32LittleEndian( l[20..] ) ) );
		}
	}

	static void ReadAdtl( ReadOnlySpan<byte> body, Dictionary<uint, string> labels, Dictionary<uint, (long, bool)> regions )
	{
		var pos = 0;
		while ( pos + 8 <= body.Length )
		{
			var id = body.Slice( pos, 4 );
			var size = (int)Math.Min( BinaryPrimitives.ReadUInt32LittleEndian( body[(pos + 4)..] ), (uint)(body.Length - pos - 8) );
			var sub = body.Slice( pos + 8, size );
			if ( (id.SequenceEqual( "labl"u8 ) || id.SequenceEqual( "note"u8 )) && size >= 4 )
			{
				var cue = BinaryPrimitives.ReadUInt32LittleEndian( sub );
				if ( id.SequenceEqual( "labl"u8 ) || !labels.ContainsKey( cue ) ) labels[cue] = Text( sub[4..] );
			}
			else if ( id.SequenceEqual( "ltxt"u8 ) && size >= 12 )
			{
				regions[BinaryPrimitives.ReadUInt32LittleEndian( sub )] = (BinaryPrimitives.ReadUInt32LittleEndian( sub[4..] ), sub.Slice( 8, 4 ).SequenceEqual( "mark"u8 ));
			}
			pos += 8 + size + (size & 1);
		}
	}

	static string Text( ReadOnlySpan<byte> bytes )
	{
		var end = bytes.IndexOf( (byte)0 );
		return System.Text.Encoding.UTF8.GetString( end >= 0 ? bytes[..end] : bytes );
	}

	internal static readonly short[] StandardMsCoefficients = [256, 0, 512, -256, 0, 0, 192, 64, 240, 0, 460, -208, 392, -232];

	public static WavDecoder OpenDecoder( ReadOnlyMemory<byte> file ) => new( Parse( file ) );

	public override string ToString() => $"{Encoding} {Channels}ch {SampleRate}Hz {FrameCount} frames";
}

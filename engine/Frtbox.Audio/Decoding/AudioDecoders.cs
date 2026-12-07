namespace Frtbox.Audio.Decoding;

public static class AudioDecoders
{
	// Outside these a header is forged, and buffers sized from it would be absurd.
	public const int MinSampleRate = 1000, MaxSampleRate = 384000;

	// Vorbis and Opus allow 255 channels.
	public const int MaxChannels = 255;

	public static IReadOnlyList<string> SourceExtensions { get; } = [".wav", ".mp3", ".ogg", ".opus", ".flac"];

	public static ContainerFormat Detect( ReadOnlySpan<byte> data )
	{
		if ( WavFile.IsWav( data ) ) return ContainerFormat.Wav;
		if ( FlacDecoder.IsFlac( data ) ) return ContainerFormat.Flac;
		if ( OpusFileDecoder.IsOggOpus( data ) ) return ContainerFormat.OggOpus;
		if ( VorbisDecoder.IsOggVorbis( data ) ) return ContainerFormat.OggVorbis;
		if ( Mp3Decoder.IsMp3( data ) ) return ContainerFormat.Mp3;
		return ContainerFormat.Unknown;
	}

	public static PreparedAudio Prepare( ReadOnlyMemory<byte> file )
	{
		PreparedAudio prepared;
		try
		{
			prepared = Detect( file.Span ) switch
			{
				ContainerFormat.Wav => new PreparedWav( WavFile.Parse( file ) ),
				ContainerFormat.Flac => new FlacFile( file ),
				ContainerFormat.OggOpus => new OpusFile( file ),
				ContainerFormat.OggVorbis => new VorbisFile( file ),
				ContainerFormat.Mp3 => new Mp3File( file ),
				_ => throw new AudioFormatException( "Unrecognised sound file" ),
			};
		}
		catch ( Exception e ) when ( e is not AudioFormatException and not OutOfMemoryException )
		{
			throw new AudioFormatException( $"Damaged sound file: {e.GetType().Name}: {e.Message}" );
		}
		if ( prepared.SampleRate is < MinSampleRate or > MaxSampleRate ) throw new AudioFormatException( $"Sample rate {prepared.SampleRate} Hz is out of range" );
		if ( prepared.Channels is < 1 or > MaxChannels ) throw new AudioFormatException( $"{prepared.Channels} channels is out of range" );
		return prepared;
	}

	public static IAudioDecoder Open( ReadOnlyMemory<byte> file ) => Open( Prepare( file ) );

	public static IAudioDecoder Open( PreparedAudio prepared )
	{
		try
		{
			return prepared.Open();
		}
		catch ( Exception e ) when ( e is not AudioFormatException and not OutOfMemoryException )
		{
			throw new AudioFormatException( $"Damaged sound file: {e.GetType().Name}: {e.Message}" );
		}
	}

	public static DecodedAudio DecodeAll( ReadOnlyMemory<byte> file )
	{
		var prepared = Prepare( file );
		using var decoder = Open( prepared );
		var wav = (prepared as PreparedWav)?.File;
		var samples = ReadToEnd( decoder );
		return new DecodedAudio( samples, decoder.Channels, decoder.SampleRate, decoder.Encoding, decoder.SourceBitsPerSample,
			wav?.LoopStart ?? -1, wav?.LoopEnd ?? 0, wav?.Cues ?? [] );
	}

	const int InitialSamples = 1 << 18;

	// Half an hour of 48 kHz stereo (about 690 MB as float).
	public const long MaxWholeSamples = 48000L * 2 * 60 * 30;

	public static float[] ReadToEnd( IAudioDecoder decoder ) =>
		TryReadToEnd( decoder, MaxWholeSamples / decoder.Channels, out var samples ) ? samples : throw new AudioFormatException( "Sound is too long to decode whole" );

	public static bool TryReadToEnd( IAudioDecoder decoder, long maxFrames, out float[] samples ) => TryReadToEnd( decoder, maxFrames, null, out samples );

	internal static bool TryReadToEnd( IAudioDecoder decoder, long maxFrames, ChannelConverter? fold, out float[] samples )
	{
		var channels = decoder.Channels;
		var stored = fold?.Outputs ?? channels;
		maxFrames = Math.Min( maxFrames, MaxWholeSamples / stored );
		var known = decoder.FrameCount >= 0 ? decoder.FrameCount - decoder.Position : -1;
		var initialFrames = (int)Math.Min( known >= 0 ? known + 1 : long.MaxValue, Math.Min( maxFrames + 1, InitialSamples / stored ) );
		var buffer = new float[Math.Max( 1024, initialFrames ) * stored];
		var chunk = fold is null ? null : new float[4096 * channels];
		long frames = 0;
		var stalls = 0;
		while ( true )
		{
			if ( frames > maxFrames ) { samples = []; return false; }
			if ( buffer.Length / stored - frames < 1024 ) Array.Resize( ref buffer, (int)Math.Min( (long)buffer.Length * 2, Math.Min( Array.MaxLength, (maxFrames + 1024) * stored ) ) );
			int got;
			try
			{
				if ( chunk is null )
				{
					got = decoder.Read( buffer.AsSpan( (int)(frames * channels) ) );
				}
				else
				{
					var room = (int)Math.Min( 4096, buffer.Length / stored - frames );
					got = decoder.Read( chunk.AsSpan( 0, room * channels ) );
					if ( got > 0 ) fold!.Convert( chunk, buffer.AsSpan( (int)(frames * stored) ), got );
				}
			}
			catch ( Exception e ) when ( e is not OutOfMemoryException )
			{
				break;
			}
			// A decoder must make progress: a few empty reads in a row end the audio rather than spin.
			if ( got <= 0 ) { if ( ++stalls >= 3 ) break; continue; }
			stalls = 0;
			frames += got;
		}
		Array.Resize( ref buffer, (int)(frames * stored) );
		Sanitize( buffer );
		samples = buffer;
		return true;
	}

	// NaN or infinity would poison every filter downstream.
	public static void Sanitize( Span<float> samples )
	{
		for ( var i = 0; i < samples.Length; i++ )
			if ( !float.IsFinite( samples[i] ) ) samples[i] = 0;
	}
}

public sealed class PreparedWav( WavFile file ) : PreparedAudio
{
	public WavFile File => file;
	public override int SampleRate => file.SampleRate;
	public override int Channels => file.Channels;
	public override long FrameCount => file.FrameCount;
	public override SourceEncoding Encoding => file.Encoding;
	public override int SourceBitsPerSample => file.BitsPerSample;
	public override IAudioDecoder Open() => new WavDecoder( file );
}

public sealed record DecodedAudio( float[] Samples, int Channels, int SampleRate, SourceEncoding Encoding, int SourceBitsPerSample,
	long LoopStart, long LoopEnd, IReadOnlyList<CuePoint> Cues )
{
	public long Frames => Samples.Length / Channels;
	public double Duration => (double)Frames / SampleRate;
}

using Frtbox.Audio.Decoding;

namespace Frtbox.Audio;

// Sandbox.SoundFormat codes, which CreateSound takes and VSound_t::format reports.
public enum EngineSoundFormat
{
	Pcm16 = 0,
	Pcm8 = 1,
	Mp3 = 2,
	Adpcm = 3,
	Opus = 4,
	Vorbis = 5,
}

public enum SoundSourceStatus
{
	Loading,
	Loaded,
	Failed,
}

public sealed record SoundLoadOptions
{
	// Longer compressed files (music) stay compressed and each voice decodes as it plays. WAV always loads whole.
	public long FullDecodeMaxBytes { get; init; } = 2 * 1024 * 1024;

	// -1 for no loop. Null keeps what the file declares.
	public long? LoopStart { get; init; }

	// Exclusive, 0 for the end of the sound. Null keeps what the file declares.
	public long? LoopEnd { get; init; }

	// Wins over LoopStart.
	public double? LoopStartSeconds { get; init; }

	// Wins over LoopEnd.
	public double? LoopEndSeconds { get; init; }

	public bool ForceMono { get; init; }

	public bool TrimSilence { get; init; }

	public bool Normalize { get; init; }

	public double GainDb { get; init; }

	public static SoundLoadOptions Default { get; } = new();
}

// Status is published last, so once it reads Loaded every other property is valid on any thread. A loaded source never
// changes; voices read it from the mixing thread without locks.
public sealed class SoundSource
{
	volatile SoundSourceStatus _status;
	SampleData? _data;
	AudioStreamSource? _stream;

	SoundSource( string name )
	{
		Name = name;
	}

	public string Name { get; }
	public SoundSourceStatus Status => _status;

	public string? Error { get; private set; }

	public int Channels { get; private set; }
	public int SampleRate { get; private set; }

	// -1 for a live stream.
	public long Frames { get; private set; }

	public double Duration => SampleRate > 0 && Frames > 0 ? (double)Frames / SampleRate : 0;
	public SourceEncoding SourceEncoding { get; private set; }

	public EngineSoundFormat Format { get; private set; }

	public int BitsPerSample { get; private set; }

	public int BytesPerSample => BitsPerSample / 8;

	public int SampleFrameSize => BytesPerSample * Channels;

	// -1 when the sound doesn't loop.
	public long LoopStart { get; private set; } = -1;

	// Exclusive, 0 for the end of the sound.
	public long LoopEnd { get; private set; }

	public IReadOnlyList<CuePoint> Cues { get; private set; } = [];

	public bool IsStreamed => _data is EncodedData;

	public AudioStreamSource? Stream => _stream;

	public long MemoryBytes => _data switch { PcmData p => p.MemoryBytes, EncodedData e => e.MemoryBytes, _ => 0 };

	public bool IsValidForPlayback => _status == SoundSourceStatus.Loaded;

	public bool FailedResourceLoad => _status == SoundSourceStatus.Failed;

	public static SoundSource CreatePending( string name ) => new( name ) { _status = SoundSourceStatus.Loading };

	public static SoundSource FromFile( string name, ReadOnlyMemory<byte> file, SoundLoadOptions? options = null )
	{
		var source = CreatePending( name );
		source.Load( file, options );
		if ( source.Status == SoundSourceStatus.Failed ) throw new AudioFormatException( source.Error ?? "Load failed" );
		return source;
	}

	// Never throws: a file that can't be decoded, whatever is wrong with it, leaves the source Failed.
	public void Load( ReadOnlyMemory<byte> file, SoundLoadOptions? options = null )
	{
		options ??= SoundLoadOptions.Default;
		try
		{
			var prepared = AudioDecoders.Prepare( file );
			var wav = (prepared as PreparedWav)?.File;
			if ( wav is not null ) Cues = wav.Cues;
			var process = SoundProcessing.Needed( options );
			var fold = prepared.Channels > MixFormat.MaxChannels;

			// Long or unknown-length compressed sounds stream. A whole decode is also held to what streaming would have
			// saved: a file that decodes to more than its header promised (a tiny file can describe hours of silence)
			// streams once it passes FullDecodeMaxBytes, rather than being held. WAV is PCM already and its length is its
			// size; processing (.meta) and folding need the whole sound and are held to the absolute whole-decode cap.
			var streamable = wav is null && !process && !fold;
			var known = prepared.FrameCount;
			var wholeFrames = Math.Max( 1, options.FullDecodeMaxBytes / (2L * prepared.Channels) );
			if ( streamable && (known < 0 || known > wholeFrames) )
			{
				Publish( new EncodedData( file, prepared ), prepared.SampleRate, prepared.Encoding, -1, 0, options );
				return;
			}

			// A source wider than the mixer takes folds to stereo chunk by chunk as it decodes, so its width costs no memory.
			float[] samples;
			var channels = fold ? 2 : prepared.Channels;
			using ( var decoder = AudioDecoders.Open( prepared ) )
			{
				if ( !AudioDecoders.TryReadToEnd( decoder, streamable ? wholeFrames : AudioDecoders.MaxWholeSamples, fold ? new ChannelConverter( prepared.Channels, 2 ) : null, out samples ) )
				{
					if ( !streamable ) throw new AudioFormatException( "Sound is too long to decode whole" );
					Publish( new EncodedData( file, prepared ), prepared.SampleRate, prepared.Encoding, -1, 0, options );
					return;
				}
			}
			if ( wav is { Encoding: SourceEncoding.Pcm8 } && !process && !fold )
			{
				var bytes = Array.ConvertAll( samples, v => (byte)Math.Clamp( (int)MathF.Round( v * 128 ) + 128, 0, 255 ) );
				Publish( PcmData.FromUInt8( bytes, wav.Channels ), wav.SampleRate, wav.Encoding, wav.LoopStart, wav.LoopEnd, options );
				return;
			}
			PublishDecoded( samples, channels, prepared.SampleRate, prepared.SourceBitsPerSample, prepared.Encoding,
				wav?.LoopStart ?? -1, wav?.LoopEnd ?? 0, options );
		}
		catch ( Exception e )
		{
			Fail( e is AudioFormatException ? e.Message : $"{e.GetType().Name}: {e.Message}" );
		}
	}

	public void LoadWithMeta( ReadOnlyMemory<byte> file, string? metaJson, SoundLoadOptions? options = null )
	{
		var settings = metaJson is null ? null : SoundImportSettings.Parse( metaJson );
		Load( file, settings?.ToLoadOptions( options ) ?? options );
	}

	void PublishDecoded( float[] samples, int channels, int rate, int bits, SourceEncoding encoding, long loopStart, long loopEnd, SoundLoadOptions options )
	{
		// The mixer takes at most 8 channels a voice (Sandbox.Audio.AudioSampler asserts it): wider sources fold to
		// stereo, as wide streams do.
		if ( channels > MixFormat.MaxChannels )
		{
			var frames = samples.Length / channels;
			var folded = new float[frames * 2];
			new ChannelConverter( channels, 2 ).Convert( samples, folded, frames );
			samples = folded;
			channels = 2;
		}

		if ( SoundProcessing.Needed( options ) )
		{
			(samples, channels, var trimmed) = SoundProcessing.Apply( samples, channels, options );
			if ( trimmed > 0 )
			{
				if ( loopStart >= 0 ) loopStart = Math.Max( 0, loopStart - trimmed );
				if ( loopEnd > 0 ) loopEnd = Math.Max( 0, loopEnd - trimmed );
				options = options with
				{
					LoopStartSeconds = options.LoopStartSeconds is { } s ? Math.Max( 0, s - (double)trimmed / rate ) : null,
					LoopEndSeconds = options.LoopEndSeconds is { } e and > 0 ? Math.Max( 0, e - (double)trimmed / rate ) : options.LoopEndSeconds,
				};
			}
		}
		Publish( PcmData.FromDecoded( samples, channels, bits ), rate, encoding, loopStart, loopEnd, options );
	}

	public void Fail( string reason )
	{
		Error = reason;
		_status = SoundSourceStatus.Failed;
	}

	// Format 3 is ADPCM, which native reads only with its wave header: raw samples in it (what the managed side's FromPcm sends
	// for 32-bit PCM) are refused as native refused them, the sound there and its voices never ready.
	public static SoundSource FromEngineData( string name, int channels, int rate, EngineSoundFormat format, long frames, long loopStart, long loopEnd, ReadOnlySpan<byte> data )
	{
		if ( channels is < 1 or > 255 ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		if ( rate <= 0 ) throw new ArgumentOutOfRangeException( nameof( rate ) );
		var source = new SoundSource( name );
		var options = new SoundLoadOptions { LoopStart = loopStart, LoopEnd = loopEnd };
		switch ( format )
		{
			case EngineSoundFormat.Pcm16:
				{
					var n = Math.Min( frames, data.Length / (2 * channels) );
					var pcm = PcmData.FromInt16Bytes( data, channels, n );
					if ( channels > MixFormat.MaxChannels ) source.PublishDecoded( Array.ConvertAll( pcm.ToInt16(), v => v / 32768f ), channels, rate, 16, SourceEncoding.Pcm16, -1, 0, options );
					else source.Publish( pcm, rate, SourceEncoding.Pcm16, -1, 0, options );
					break;
				}
			case EngineSoundFormat.Pcm8:
				{
					var n = (int)Math.Min( frames, data.Length / channels );
					var bytes = data[..(n * channels)].ToArray();
					if ( channels > MixFormat.MaxChannels ) source.PublishDecoded( Array.ConvertAll( bytes, v => (v - 128) / 128f ), channels, rate, 16, SourceEncoding.Pcm8, -1, 0, options );
					else source.Publish( PcmData.FromUInt8( bytes, channels ), rate, SourceEncoding.Pcm8, -1, 0, options );
					break;
				}
			case EngineSoundFormat.Adpcm:
				source.PublishUndecodable( channels, rate, frames, format, "ADPCM data without its wave header, which native refused" );
				break;
			case EngineSoundFormat.Mp3:
			case EngineSoundFormat.Vorbis:
			case EngineSoundFormat.Opus:
				{
					try
					{
						using var decoder = AudioDecoders.Open( data.ToArray() );
						if ( decoder.Channels != channels || decoder.SampleRate != rate )
							throw new AudioFormatException( $"{format} data is {decoder.Channels}ch {decoder.SampleRate} Hz, not the declared {channels}ch {rate} Hz" );
						var samples = AudioDecoders.ReadToEnd( decoder );
						if ( frames > 0 && samples.Length / channels != frames )
							throw new AudioFormatException( $"{format} data has {samples.Length / channels} frames, not the declared {frames}" );
						source.Publish( PcmData.FromDecoded( samples, channels, 16 ), rate, decoder.Encoding, -1, 0, options );
					}
					catch ( Exception e )
					{
						// As in the native engine: the sound exists, its voices never become ready and finish at once.
						source.PublishUndecodable( channels, rate, frames, format, e.Message );
					}
					break;
				}
			default:
				source.Fail( $"Unsupported engine sound format {format}" );
				break;
		}
		return source;
	}

	public static SoundSource FromInt16( string name, short[] samples, int channels, int rate, long loopStart = -1, long loopEnd = 0 )
	{
		var source = new SoundSource( name );
		source.Publish( PcmData.FromInt16( samples, channels ), rate, SourceEncoding.Pcm16, loopStart, loopEnd, SoundLoadOptions.Default );
		return source;
	}

	public static SoundSource FromFloat( string name, float[] samples, int channels, int rate, long loopStart = -1, long loopEnd = 0 )
	{
		var source = new SoundSource( name );
		source.PublishDecoded( samples, channels, rate, 32, SourceEncoding.Float32, loopStart, loopEnd, SoundLoadOptions.Default );
		return source;
	}

	internal static SoundSource FromData( string name, SampleData data, int rate )
	{
		var source = new SoundSource( name );
		source.Publish( data, rate, SourceEncoding.Float32, -1, 0, SoundLoadOptions.Default );
		return source;
	}

	internal static SoundSource ForStream( AudioStreamSource stream )
	{
		var source = new SoundSource( stream.Name )
		{
			_stream = stream,
			Channels = stream.Channels,
			SampleRate = stream.SampleRate,
			Frames = -1,
			SourceEncoding = SourceEncoding.Pcm16,
			Format = EngineSoundFormat.Pcm16,
			BitsPerSample = 16,
		};
		source._status = SoundSourceStatus.Loaded;
		return source;
	}

	void PublishUndecodable( int channels, int rate, long frames, EngineSoundFormat format, string reason )
	{
		Channels = channels;
		SampleRate = rate;
		Frames = frames;
		Format = format;
		BitsPerSample = 16;
		Error = reason;
		_status = SoundSourceStatus.Loaded;
	}

	void Publish( SampleData data, int rate, SourceEncoding encoding, long fileLoopStart, long fileLoopEnd, SoundLoadOptions options )
	{
		_data = data;
		Channels = data.Channels;
		SampleRate = rate;
		Frames = data.Frames;
		SourceEncoding = encoding;
		// Format and BitsPerSample describe what is held. 8-bit PCM stays 8-bit; sources finer than 16-bit (24/32-bit and
		// float WAV, 24-bit FLAC) are held as float, which the engine codes as format 3 with 32 bits (FromPcm's own
		// convention); ADPCM and everything else is held as 16-bit PCM. Compressed sources keep their codec's code.
		BitsPerSample = data is PcmData { IsFloat: true } ? 32 : data is PcmData { IsUInt8: true } ? 8 : 16;
		Format = BitsPerSample switch
		{
			8 => EngineSoundFormat.Pcm8,
			32 => EngineSoundFormat.Adpcm,
			_ => encoding switch
			{
				SourceEncoding.Mp3 => EngineSoundFormat.Mp3,
				SourceEncoding.Vorbis => EngineSoundFormat.Vorbis,
				SourceEncoding.Opus => EngineSoundFormat.Opus,
				_ => EngineSoundFormat.Pcm16,
			},
		};

		var loopStart = options.LoopStartSeconds is { } startSeconds ? (long)Math.Round( startSeconds * rate ) : options.LoopStart ?? fileLoopStart;
		var loopEnd = options.LoopEndSeconds is { } endSeconds ? (long)Math.Round( endSeconds * rate ) : options.LoopEnd ?? fileLoopEnd;
		if ( Frames >= 0 )
		{
			if ( loopEnd < 0 || loopEnd > Frames ) loopEnd = 0;
			var limit = loopEnd > 0 ? loopEnd : Frames;
			if ( loopStart < -1 || loopStart >= limit ) loopStart = -1;
		}
		LoopStart = loopStart;
		LoopEnd = loopStart < 0 ? 0 : loopEnd;
		_status = SoundSourceStatus.Loaded;
	}

	public SoundVoice? CreateVoice()
	{
		if ( _status != SoundSourceStatus.Loaded ) return null;
		if ( _stream is not null ) return new SoundVoice( this, _stream.OpenCursor() );
		if ( _data is null ) return SoundVoice.Failed( this );
		try
		{
			return new SoundVoice( this, _data.OpenCursor() );
		}
		catch ( Exception e )
		{
			AudioDiagnostics.Report( $"Can't play \"{Name}\": {e.GetType().Name}: {e.Message}" );
			return SoundVoice.Failed( this );
		}
	}

	// Ten minutes of 48 kHz stereo.
	public const long MaxExportSamples = 48000L * 2 * 60 * 10;

	// Other channel counts are downmixed by averaging, so loud multichannel audio doesn't clip.

	public short[]? GetSamples16( bool keepStereo )
	{
		if ( _status != SoundSourceStatus.Loaded || _data is null ) return null;
		short[] all;
		if ( _data is PcmData pcm )
		{
			all = pcm.ToInt16();
		}
		else
		{
			// A streamed source decodes here, on the caller's thread, straight into the 16-bit result: its length is exact
			// (every prepared file counts its own), so the result is allocated once, and capped.
			var prepared = ((EncodedData)_data).Prepared;
			if ( prepared.FrameCount < 0 || prepared.FrameCount * Channels > MaxExportSamples ) return null;
			all = new short[prepared.FrameCount * Channels];
			try
			{
				using var decoder = AudioDecoders.Open( prepared );
				var chunk = new float[4096 * Channels];
				var at = 0;
				var stalls = 0;
				while ( at < all.Length && stalls < 3 )
				{
					var got = decoder.Read( chunk.AsSpan( 0, Math.Min( chunk.Length, all.Length - at ) ) ) * Channels;
					if ( got <= 0 ) { stalls++; continue; }
					stalls = 0;
					for ( var i = 0; i < got; i++ ) all[at + i] = PcmData.ToInt16( float.IsFinite( chunk[i] ) ? chunk[i] : 0 );
					at += got;
				}
				if ( at < all.Length ) Array.Resize( ref all, at );
			}
			catch ( Exception )
			{
				return null;
			}
		}

		var channels = Channels;
		if ( channels == 1 || (keepStereo && channels == 2) ) return all;

		var mono = new short[all.Length / channels];
		for ( var f = 0; f < mono.Length; f++ )
		{
			var sum = 0;
			for ( var c = 0; c < channels; c++ ) sum += all[f * channels + c];
			mono[f] = (short)Math.Round( sum / (double)channels );
		}
		return mono;
	}

	public override string ToString() => $"{Name}: {Status} {Channels}ch {SampleRate} Hz {Frames} frames ({SourceEncoding})";
}

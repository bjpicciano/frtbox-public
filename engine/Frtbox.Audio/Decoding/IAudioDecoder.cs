namespace Frtbox.Audio.Decoding;

public enum SourceEncoding
{
	Unknown,
	Pcm8,
	Pcm16,
	Pcm24,
	Pcm32,
	Float32,
	Float64,
	MsAdpcm,
	ImaAdpcm,
	ALaw,
	MuLaw,
	Mp3,
	Vorbis,
	Opus,
	Flac,
}

public enum ContainerFormat
{
	Unknown,
	Wav,
	Mp3,
	OggVorbis,
	OggOpus,
	Flac,
}

// Not thread safe: one decoder belongs to one reader at a time.
public interface IAudioDecoder : IDisposable
{
	int SampleRate { get; }
	int Channels { get; }

	// -1 when the file doesn't say and the decoder hasn't reached the end.
	long FrameCount { get; }

	SourceEncoding Encoding { get; }

	int SourceBitsPerSample { get; }

	long Position { get; }

	int Read( Span<float> destination );

	void Seek( long frame );
}

// An exception out of Read or Seek (a third-party codec, or a bug) never reaches the caller: the decoder stops for good and sets Failed.
internal interface IGuardedDecoder
{
	bool Failed { get; }
}

// Immutable and shared by every decoder opened over it; Open is thread safe.
public abstract class PreparedAudio
{
	public abstract int SampleRate { get; }
	public abstract int Channels { get; }

	// -1 when the file doesn't say, or says something it can't hold.
	public abstract long FrameCount { get; }

	public abstract SourceEncoding Encoding { get; }
	public abstract int SourceBitsPerSample { get; }

	// True when a seek costs a small, fixed amount of decoding, so it may be served on the thread that asks.
	internal virtual bool SeeksInBoundedWork => false;

	public abstract IAudioDecoder Open();
}

public sealed record CuePoint( uint Id, long Position, string? Label, long Length );

// End is exclusive.
public sealed record SamplerLoop( uint CueId, int Type, long Start, long End, int PlayCount );

public sealed class AudioFormatException( string message ) : Exception( message );

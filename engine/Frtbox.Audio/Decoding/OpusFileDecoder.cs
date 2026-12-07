using System.Buffers.Binary;
using Concentus;

namespace Frtbox.Audio.Decoding;

// Only the first link of a chained file plays.
public sealed class OpusFile : PreparedAudio
{
	internal const int Rate = 48000;

	internal readonly ReadOnlyMemory<byte> Data;
	internal readonly List<OggPage> Pages;
	internal readonly uint Serial;
	internal readonly int HeadPage;
	internal readonly int PreSkip;
	internal readonly float Gain;
	internal readonly byte Family;
	internal readonly byte Streams, Coupled;
	internal readonly byte[] Mapping = [];

	internal readonly ((int Page, int Segment) At, long Start)[] Packets;

	public override int SampleRate => Rate;
	public override int Channels { get; }
	public override long FrameCount { get; }
	public override SourceEncoding Encoding => SourceEncoding.Opus;
	public override int SourceBitsPerSample => 16;

	// For information only: Opus always decodes at 48 kHz here.
	public int InputSampleRate { get; }

	internal override bool SeeksInBoundedWork => true;

	public OpusFile( ReadOnlyMemory<byte> file )
	{
		Data = file;
		Pages = Ogg.ReadPages( file.Span );
		HeadPage = Pages.FindIndex( p => p.FirstPage && file.Span.Slice( p.Body, Math.Min( 8, p.Length - (p.Body - p.Offset) ) ).SequenceEqual( "OpusHead"u8 ) );
		if ( HeadPage < 0 ) throw new AudioFormatException( "No Opus stream in this Ogg file" );
		Serial = Pages[HeadPage].Serial;

		var reader = new OggPacketReader( file, Pages, Serial, HeadPage );
		if ( !reader.TryNext( out var idPacket ) || idPacket.Length < 19 ) throw new AudioFormatException( "Opus header truncated" );
		var id = idPacket.ToArray();
		if ( id[8] >> 4 != 0 ) throw new AudioFormatException( $"Unsupported Opus version {id[8]}" );
		Channels = id[9];
		PreSkip = BinaryPrimitives.ReadUInt16LittleEndian( id.AsSpan( 10 ) );
		InputSampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian( id.AsSpan( 12 ) );
		Gain = MathF.Pow( 10, BinaryPrimitives.ReadInt16LittleEndian( id.AsSpan( 16 ) ) / (20f * 256) );
		Family = id[18];
		if ( Channels == 0 ) throw new AudioFormatException( "Opus header declares no channels" );
		if ( Family == 0 )
		{
			if ( Channels > 2 ) throw new AudioFormatException( "Opus mapping family 0 allows at most 2 channels" );
		}
		else if ( Family == 1 && Channels <= 8 && id.Length >= 21 + Channels && id[19] > 0 && id[20] <= id[19] )
		{
			Streams = id[19];
			Coupled = id[20];
			Mapping = id.AsSpan( 21, Channels ).ToArray();
		}
		else
		{
			throw new AudioFormatException( $"Unsupported Opus channel mapping family {Family} with {Channels} channels" );
		}

		if ( !reader.TryNext( out var tags ) || !tags.StartsWith( "OpusTags"u8 ) ) throw new AudioFormatException( "Opus comment header missing" );

		var packets = new List<((int, int), long)>();
		long position = 0;
		while ( true )
		{
			var at = reader.Position;
			if ( !reader.TryNext( out var packet ) ) break;
			var frames = PacketFrames( packet );
			if ( frames <= 0 ) continue;
			packets.Add( (at, position) );
			position += frames;
		}
		Packets = packets.ToArray();

		// The decoder is created here once, so a header Concentus rejects fails the load rather than a voice.
		OpusCodec.UseManagedOnly();
		try
		{
			var probe = Family == 0 ? OpusCodecFactory.CreateDecoder( Rate, Channels ) : (object)OpusCodecFactory.CreateMultiStreamDecoder( Rate, Channels, Streams, Coupled, Mapping );
			(probe as IDisposable)?.Dispose();
		}
		catch ( Exception e )
		{
			throw new AudioFormatException( $"Opus header rejected: {e.Message}" );
		}

		var last = Pages.FindLastIndex( p => p.Serial == Serial && p.Granule >= 0 );
		var granule = last >= 0 ? Pages[last].Granule : position;
		FrameCount = Math.Max( 0, Math.Min( granule, position ) - PreSkip );
	}

	public override IAudioDecoder Open() => new OpusFileDecoder( this );

	internal static int PacketFrames( ReadOnlySpan<byte> packet )
	{
		if ( packet.IsEmpty ) return 0;
		var toc = packet[0];
		var config = toc >> 3;
		var size = config < 12 ? (config & 3) switch { 0 => 480, 1 => 960, 2 => 1920, _ => 2880 }
			: config < 16 ? ((config & 1) == 0 ? 480 : 960)
			: (config & 3) switch { 0 => 120, 1 => 240, 2 => 480, _ => 960 };
		var count = (toc & 3) switch { 0 => 1, 1 or 2 => 2, _ => packet.Length < 2 ? 0 : packet[1] & 0x3F };
		var frames = size * count;
		return frames <= 5760 ? frames : 0;
	}
}

public sealed class OpusFileDecoder : IAudioDecoder, IGuardedDecoder
{
	// RFC 7845 asks for at least 80 ms; measured, a restarted decoder needs 240 ms to come within 60 dB of the continuous decode.
	const int PreRoll = 11520;
	const int MaxPacketFrames = 5760;

	readonly OpusFile _file;
	readonly OggPacketReader _packets;
	readonly IOpusDecoder? _decoder;
	readonly IOpusMultiStreamDecoder? _multistream;
	readonly float[] _pcm;

	long _decoded;
	int _pcmFrames;
	int _pcmRead;
	long _position;

	static OpusFileDecoder() => OpusCodec.UseManagedOnly();

	public static bool IsOggOpus( ReadOnlySpan<byte> data )
	{
		if ( !Ogg.IsOgg( data ) || data.Length < 28 ) return false;
		var body = 27 + data[26];
		return data.Length >= body + 8 && data.Slice( body, 8 ).SequenceEqual( "OpusHead"u8 );
	}

	public OpusFileDecoder( ReadOnlyMemory<byte> file ) : this( new OpusFile( file ) ) { }

	public OpusFileDecoder( OpusFile file )
	{
		OpusCodec.UseManagedOnly();
		_file = file;
		_packets = new OggPacketReader( file.Data, file.Pages, file.Serial, file.HeadPage );
		if ( file.Family == 0 ) _decoder = OpusCodecFactory.CreateDecoder( OpusFile.Rate, file.Channels );
		else _multistream = OpusCodecFactory.CreateMultiStreamDecoder( OpusFile.Rate, file.Channels, file.Streams, file.Coupled, file.Mapping );
		_pcm = new float[MaxPacketFrames * file.Channels];
		Restart( 0 );
	}

	public int SampleRate => OpusFile.Rate;
	public int Channels => _file.Channels;

	public int InputSampleRate => _file.InputSampleRate;

	public long FrameCount => _file.FrameCount;
	public SourceEncoding Encoding => SourceEncoding.Opus;
	public int SourceBitsPerSample => 16;
	public long Position => _position;

	public void Dispose() { }

	bool _failed;

	bool IGuardedDecoder.Failed => _failed;

	public int Read( Span<float> destination )
	{
		if ( _failed ) return 0;
		try
		{
			return ReadCore( destination );
		}
		catch ( Exception )
		{
			_failed = true;
			return 0;
		}
	}

	public void Seek( long frame )
	{
		if ( _failed ) return;
		try
		{
			SeekCore( frame );
		}
		catch ( Exception )
		{
			_failed = true;
		}
	}

	int ReadCore( Span<float> destination )
	{
		var channels = Channels;
		var total = FrameCount;
		var preSkip = _file.PreSkip;
		var gain = _file.Gain;
		var frames = destination.Length / channels;
		var written = 0;
		while ( written < frames && _position < total )
		{
			if ( _pcmRead >= _pcmFrames && !DecodePacket() ) break;

			var bufferStart = _decoded - _pcmFrames;
			var firstUsable = preSkip + _position - bufferStart;
			if ( firstUsable > _pcmRead ) _pcmRead = (int)Math.Min( firstUsable, _pcmFrames );
			var take = (int)Math.Min( Math.Min( frames - written, _pcmFrames - _pcmRead ), total - _position );
			if ( take <= 0 ) continue;

			var src = _pcm.AsSpan( _pcmRead * channels, take * channels );
			var dst = destination.Slice( written * channels, take * channels );
			if ( gain == 1 ) src.CopyTo( dst );
			else for ( var i = 0; i < src.Length; i++ ) dst[i] = src[i] * gain;
			_pcmRead += take;
			_position += take;
			written += take;
		}
		return written;
	}

	bool DecodePacket()
	{
		while ( _packets.TryNext( out var packet ) )
		{
			var expected = OpusFile.PacketFrames( packet );
			if ( expected <= 0 ) continue;
			int frames;
			try
			{
				frames = _decoder is not null
					? _decoder.Decode( packet, _pcm, MaxPacketFrames, false )
					: _multistream!.DecodeMultistream( packet, _pcm, MaxPacketFrames, false );
			}
			catch ( Exception )
			{
				frames = 0;
			}
			if ( frames <= 0 || frames > MaxPacketFrames )
			{
				// A packet that won't decode keeps its time slot, as silence, so the timeline stays put.
				frames = expected;
				_pcm.AsSpan( 0, frames * Channels ).Clear();
			}
			_pcmFrames = frames;
			_pcmRead = 0;
			_decoded += frames;
			return true;
		}
		return false;
	}

	void Restart( int packet )
	{
		_decoder?.ResetState();
		_multistream?.ResetState();
		var packets = _file.Packets;
		if ( packet < packets.Length )
		{
			_packets.SeekTo( packets[packet].At );
			_decoded = packets[packet].Start;
		}
		else
		{
			_packets.SeekTo( (_file.Pages.Count, 0) );
			_decoded = packets.Length > 0 ? packets[^1].Start : 0;
		}
		_pcmFrames = 0;
		_pcmRead = 0;
		_position = Math.Max( 0, _decoded - _file.PreSkip );
	}

	void SeekCore( long frame )
	{
		frame = Math.Clamp( frame, 0, FrameCount );
		if ( frame == _position ) return;
		var target = frame + _file.PreSkip;

		var packets = _file.Packets;
		var want = target - PreRoll;
		int lo = 0, hi = packets.Length - 1, start = 0;
		while ( lo <= hi )
		{
			var mid = (lo + hi) / 2;
			if ( packets[mid].Start <= want ) { start = mid; lo = mid + 1; }
			else hi = mid - 1;
		}
		Restart( start );

		while ( true )
		{
			if ( !DecodePacket() ) { _position = frame; return; }
			if ( _decoded > target )
			{
				_pcmRead = (int)(target - (_decoded - _pcmFrames));
				if ( _pcmRead < 0 ) _pcmRead = 0;
				_position = frame;
				return;
			}
		}
	}
}

internal static class OpusCodec
{
	static int _done;

	// Concentus would otherwise probe for any opus library on the path, and the codec would then differ between machines.
	public static void UseManagedOnly()
	{
		if ( Interlocked.Exchange( ref _done, 1 ) == 0 ) OpusCodecFactory.AttemptToUseNativeLibrary = false;
	}
}

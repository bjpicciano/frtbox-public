namespace Frtbox.Audio.Decoding;

internal readonly record struct VorbisPacketEntry( int Page, byte Segment, ushort Frames, long Start )
{
	public long End => Start + Frames;
}

internal sealed class VorbisLink
{
	public required VorbisSetup Setup;
	public required int[] Pages;
	// The first, and the first after a hole, finish no frames.
	public required VorbisPacketEntry[] Packets;
	public long Trim;
	public long Frames;
	public long FirstFrame;
}

// Frames are counted from packet block sizes (§4.3.8), never from granule positions, which only supply the trims; the end
// trim is taken against the page before the last, as libvorbis does. A chained file plays its links back to back, as s&box does.
public sealed class VorbisFile : PreparedAudio
{
	public const int MaxLinks = 256;

	internal readonly ReadOnlyMemory<byte> Data;
	internal readonly List<OggPage> Pages;
	internal readonly VorbisLink[] Links;

	public override int SampleRate { get; }
	public override int Channels { get; }
	public override long FrameCount { get; }
	public override SourceEncoding Encoding => SourceEncoding.Vorbis;
	public override int SourceBitsPerSample => 16;
	internal override bool SeeksInBoundedWork => true;

	public VorbisFile( ReadOnlyMemory<byte> file )
	{
		Data = file;
		var pages = Pages = Ogg.ReadPages( file.Span );
		if ( pages.Count == 0 ) throw new AudioFormatException( "Not an Ogg file" );

		var budget = new VorbisBudget();
		var setups = new List<(byte[] Identification, byte[] Setup, VorbisSetup Parsed)>();
		var links = new List<VorbisLink>();
		long total = 0;
		AudioFormatException? firstError = null;
		foreach ( var (first, end) in Ogg.SplitChain( pages ) )
		{
			if ( links.Count == MaxLinks ) break;
			VorbisLink link;
			try
			{
				var found = ReadLink( file, pages, first, end, budget, setups );
				if ( found is null ) continue;
				link = found;
			}
			catch ( AudioFormatException e )
			{
				// A broken link after a good one is skipped; a file whose links are all broken fails with the first reason.
				firstError ??= e;
				continue;
			}
			if ( links.Count == 0 )
			{
				SampleRate = link.Setup.SampleRate;
				Channels = link.Setup.Channels;
			}
			else if ( link.Setup.SampleRate != SampleRate || link.Setup.Channels != Channels )
			{
				throw new AudioFormatException( "Chained Vorbis links differ in sample rate or channel count" );
			}
			link.FirstFrame = total;
			total += link.Frames;
			links.Add( link );
		}
		if ( links.Count == 0 ) throw firstError ?? new AudioFormatException( "No Vorbis stream in this Ogg file" );
		Links = links.ToArray();
		FrameCount = total;
	}

	public override IAudioDecoder Open() => new VorbisDecoder( this );

	static VorbisLink? ReadLink( ReadOnlyMemory<byte> file, List<OggPage> all, int first, int end, VorbisBudget budget, List<(byte[], byte[], VorbisSetup)> setups )
	{
		var span = file.Span;
		var head = -1;
		for ( var i = first; i < end && head < 0; i++ )
		{
			var p = all[i];
			if ( p.FirstPage && p.Body + 7 <= p.Offset + p.Length && span[p.Body] == 1 && span.Slice( p.Body + 1, 6 ).SequenceEqual( "vorbis"u8 ) ) head = i;
		}
		if ( head < 0 ) return null;
		var serial = all[head].Serial;
		var count = 0;
		for ( var i = head; i < end; i++ )
			if ( all[i].Serial == serial ) count++;
		var own = new int[count];
		count = 0;
		for ( var i = head; i < end; i++ )
			if ( all[i].Serial == serial ) own[count++] = i;

		// Headers are read whole (a comment header can carry pictures); audio packets are cut at what a decode can read.
		var reader = new OggStreamReader( file, all, own, file.Length );
		if ( !reader.TryNext( out var id ) ) throw new AudioFormatException( "Vorbis headers truncated" );
		var identification = id.ToArray();
		if ( !reader.TryNext( out var comment ) || reader.AfterHole ) throw new AudioFormatException( "Vorbis headers truncated" );
		if ( comment.Length < 7 || comment[0] != 3 || !comment.Slice( 1, 6 ).SequenceEqual( "vorbis"u8 ) ) throw new AudioFormatException( "Vorbis comment header missing" );
		if ( !reader.TryNext( out var setupPacket ) || reader.AfterHole ) throw new AudioFormatException( "Vorbis headers truncated" );

		VorbisSetup? setup = null;
		foreach ( var (i, s, parsed) in setups )
			if ( i.AsSpan().SequenceEqual( identification ) && s.AsSpan().SequenceEqual( setupPacket ) ) { setup = parsed; break; }
		if ( setup is null )
		{
			setup = VorbisSetup.Parse( identification, setupPacket, budget );
			setups.Add( (identification, setupPacket.ToArray(), setup) );
		}

		// A packet finishes a quarter of its block and of the one before (none for the first, or the first after a hole).
		var packets = new List<VorbisPacketEntry>();
		var previous = 0;
		long time = 0;
		var page = -1;
		long pageTime = 0;
		bool resetOnPage = false, pendingReset = false;
		(long Time, long Granule)? firstPage = null, lastPage = null, beforeLast = null;
		var resetBeforeLast = false;
		void ClosePage()
		{
			if ( page < 0 ) return;
			var done = (pageTime, all[own[page]].Granule);
			firstPage ??= done;
			beforeLast = lastPage;
			resetBeforeLast = resetOnPage;
			lastPage = done;
			resetOnPage = false;
		}
		while ( reader.TryNext( out var packet ) )
		{
			if ( reader.AfterHole ) { previous = 0; pendingReset = true; }
			var block = setup.PacketBlockSize( packet );
			if ( block == 0 ) continue;
			var frames = previous == 0 ? 0 : previous / 4 + block / 4;
			var (startPage, startSegment) = reader.PacketStart;
			packets.Add( new VorbisPacketEntry( startPage, (byte)startSegment, (ushort)frames, time ) );
			time += frames;
			previous = block;
			if ( reader.PacketEndPage != page ) { ClosePage(); page = reader.PacketEndPage; }
			resetOnPage |= pendingReset;
			pendingReset = false;
			pageTime = time;
		}
		ClosePage();

		long trim = 0, cut = 0;
		var longBlock = setup.BlockSize1;
		if ( firstPage is { } f && lastPage is { } l )
		{
			if ( beforeLast is null )
			{
				// One audio page: the specification cuts the end, assuming the stream starts at zero.
				var excess = l.Time - l.Granule;
				if ( l.Granule >= 0 && excess > 0 && excess <= longBlock ) cut = excess;
			}
			else
			{
				// Granule g of a trimmed stream plays at decoder time g + trim; of a stream starting at g0 > 0, at g − g0.
				var startTrim = f.Granule >= 0 ? f.Time - f.Granule : 0;
				if ( startTrim > 0 && startTrim <= longBlock ) trim = startTrim;
				var shift = trim > 0 ? trim : startTrim <= 0 ? startTrim : 0;
				long endTrim = -1;
				if ( beforeLast is { } b && b.Granule >= 0 && !resetBeforeLast && l.Granule >= b.Granule )
					endTrim = (l.Time - b.Time) - (l.Granule - b.Granule);
				else if ( l.Granule >= 0 )
					endTrim = l.Time - (l.Granule + shift);
				if ( endTrim >= 0 && endTrim <= longBlock ) cut = endTrim;
			}
		}
		var linkFrames = Math.Max( 0, time - trim - cut );
		return new VorbisLink { Setup = setup, Pages = own, Packets = packets.ToArray(), Trim = Math.Min( trim, time ), Frames = linkFrames };
	}
}

// A seek restarts at the packet before the target's: its right half is all the overlap needs.
// Channels beyond stereo come out in WAV order, as every other format here.
public sealed class VorbisDecoder : IAudioDecoder, IGuardedDecoder
{
	readonly VorbisFile _file;
	readonly int _channels;
	readonly int[] _order;
	VorbisLink _link;
	int _linkIndex;
	OggStreamReader _reader;
	VorbisPacketDecoder _decoder;
	// Kept once made, so moving between links allocates nothing after the first time.
	readonly OggStreamReader?[] _readers;
	readonly List<VorbisPacketDecoder> _decoders = new( 1 );
	int _pcmFrames, _pcmRead;
	long _time;
	long _position;

	public static bool IsOggVorbis( ReadOnlySpan<byte> data )
	{
		if ( !Ogg.IsOgg( data ) || data.Length < 28 ) return false;
		var body = 27 + data[26];
		return data.Length >= body + 7 && data[body] == 1 && data.Slice( body + 1, 6 ).SequenceEqual( "vorbis"u8 );
	}

	public VorbisDecoder( ReadOnlyMemory<byte> file ) : this( new VorbisFile( file ) ) { }

	public VorbisDecoder( VorbisFile file )
	{
		_file = file;
		_channels = file.Channels;
		_order = VorbisChannelOrder.ToWav( _channels );
		_readers = new OggStreamReader?[file.Links.Length];
		_link = file.Links[0];
		_decoder = null!;
		_reader = null!;
		StartLink( 0 );
	}

	public int SampleRate => _file.SampleRate;
	public int Channels => _channels;
	public long FrameCount => _file.FrameCount;
	public SourceEncoding Encoding => SourceEncoding.Vorbis;
	public int SourceBitsPerSample => 16;
	public long Position => _position;

	void StartLink( int index )
	{
		var link = _file.Links[index];
		if ( _decoder is null || !ReferenceEquals( link.Setup, _decoder.Setup ) )
		{
			VorbisPacketDecoder? decoder = null;
			foreach ( var d in _decoders )
				if ( ReferenceEquals( d.Setup, link.Setup ) ) decoder = d;
			if ( decoder is null ) _decoders.Add( decoder = new VorbisPacketDecoder( link.Setup ) );
			_decoder = decoder;
		}
		_reader = _readers[index] ??= new OggStreamReader( _file.Data, _file.Pages, link.Pages, link.Setup.MaxPacketBytes );
		_link = link;
		_linkIndex = index;
		_decoder.Reset();
		_pcmFrames = _pcmRead = 0;
		_time = 0;
		if ( link.Packets.Length > 0 ) _reader.Seek( link.Packets[0].Page, link.Packets[0].Segment );
		else _reader.Seek( link.Pages.Length, 0 );
	}

	bool NextPacket()
	{
		while ( _reader.TryNext( out var packet ) )
		{
			if ( _reader.AfterHole ) _decoder.Reset();
			if ( !_decoder.Decode( packet ) ) continue;
			if ( _decoder.Frames == 0 ) continue;
			_pcmFrames = _decoder.Frames;
			_pcmRead = 0;
			return true;
		}
		_pcmFrames = _pcmRead = 0;
		return false;
	}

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
		var channels = _channels;
		var frames = (int)Math.Min( destination.Length / channels, FrameCount - _position );
		var written = 0;
		while ( written < frames )
		{
			var link = _link;
			var end = link.Trim + link.Frames;
			if ( _time >= end || (_pcmRead >= _pcmFrames && !NextPacket()) )
			{
				if ( _linkIndex + 1 >= _file.Links.Length ) break;
				StartLink( _linkIndex + 1 );
				continue;
			}
			var available = _pcmFrames - _pcmRead;
			if ( _time < link.Trim )
			{
				var skip = (int)Math.Min( available, link.Trim - _time );
				_pcmRead += skip;
				_time += skip;
				continue;
			}
			var take = (int)Math.Min( Math.Min( frames - written, available ), end - _time );
			Interleave( destination.Slice( written * channels, take * channels ), take );
			_pcmRead += take;
			_time += take;
			written += take;
		}
		_position += written;
		return written;
	}

	void Interleave( Span<float> destination, int frames )
	{
		var pcm = _decoder.Pcm;
		var start = _pcmRead;
		var channels = _channels;
		if ( channels == 1 )
		{
			pcm[0].AsSpan( start, frames ).CopyTo( destination );
			return;
		}
		if ( channels == 2 )
		{
			var l = pcm[0].AsSpan( start, frames );
			var r = pcm[1].AsSpan( start, frames );
			for ( var i = 0; i < frames; i++ )
			{
				destination[2 * i] = l[i];
				destination[2 * i + 1] = r[i];
			}
			return;
		}
		for ( var c = 0; c < channels; c++ )
		{
			var src = pcm[_order[c]].AsSpan( start, frames );
			for ( var i = 0; i < frames; i++ ) destination[i * channels + c] = src[i];
		}
	}

	void SeekCore( long frame )
	{
		frame = Math.Clamp( frame, 0, FrameCount );
		var links = _file.Links;
		var index = 0;
		while ( index < links.Length - 1 && frame >= links[index].FirstFrame + links[index].Frames ) index++;
		var link = links[index];
		if ( frame >= link.FirstFrame + link.Frames )
		{
			StartLink( links.Length - 1 );
			_reader.Seek( _link.Pages.Length, 0 );
			_time = _link.Trim + _link.Frames;
			_position = FrameCount;
			return;
		}

		var time = frame - link.FirstFrame + link.Trim;
		var packets = link.Packets;
		// The first packet whose output reaches past the target; it always has a packet before it (the first finishes nothing).
		int lo = 1, hi = packets.Length - 1;
		while ( lo < hi )
		{
			var mid = (lo + hi) >> 1;
			if ( packets[mid].End > time ) hi = mid;
			else lo = mid + 1;
		}
		var target = lo;
		if ( index != _linkIndex ) StartLink( index );
		_decoder.Reset();
		var from = packets[target - 1];
		_reader.Seek( from.Page, from.Segment );
		_position = frame;
		if ( !NextPacket() )
		{
			_time = link.Trim + link.Frames;
			return;
		}
		_time = time;
		_pcmRead = (int)Math.Clamp( time - packets[target].Start, 0, _pcmFrames );
	}

	public void Dispose() { }
}

internal static class VorbisChannelOrder
{
	public static int[] ToWav( int channels ) => channels switch
	{
		3 => [0, 2, 1],                   // L C R → FL FR FC
		5 => [0, 2, 1, 3, 4],             // FL C FR RL RR → FL FR FC BL BR
		6 => [0, 2, 1, 5, 3, 4],          // FL C FR RL RR LFE → FL FR FC LFE BL BR
		7 => [0, 2, 1, 6, 5, 3, 4],       // FL C FR SL SR RC LFE → FL FR FC LFE BC SL SR
		8 => [0, 2, 1, 7, 5, 6, 3, 4],    // FL C FR SL SR RL RR LFE → FL FR FC LFE BL BR SL SR
		_ => Enumerable.Range( 0, channels ).ToArray(),
	};
}

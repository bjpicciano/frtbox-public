using System.Buffers.Binary;

namespace Frtbox.Audio.Decoding;

internal readonly record struct OggPage( int Offset, int Length, long Granule, uint Serial, uint Sequence, byte HeaderType, byte Segments )
{
	public int SegmentTable => Offset + 27;
	public int Body => Offset + 27 + Segments;

	public bool Continued => (HeaderType & 1) != 0;
	public bool FirstPage => (HeaderType & 2) != 0;
	public bool LastPage => (HeaderType & 4) != 0;
}

// A page whose CRC doesn't match is not a page, as in libogg: scanning resumes at the next capture pattern after its first byte.
internal static class Ogg
{
	static readonly uint[] CrcTable = BuildCrcTable();

	public static bool IsOgg( ReadOnlySpan<byte> data ) => data.Length >= 4 && data[..4].SequenceEqual( "OggS"u8 );

	static uint[] BuildCrcTable()
	{
		var table = new uint[256];
		for ( uint i = 0; i < 256; i++ )
		{
			var r = i << 24;
			for ( var bit = 0; bit < 8; bit++ ) r = (r << 1) ^ ((r & 0x80000000) != 0 ? 0x04C11DB7u : 0);
			table[i] = r;
		}
		return table;
	}

	// Polynomial 0x04C11DB7, no reflection, the CRC field itself taken as zero.
	public static uint Crc( ReadOnlySpan<byte> page )
	{
		uint crc = 0;
		var table = CrcTable;
		for ( var i = 0; i < page.Length; i++ )
		{
			var b = i is >= 22 and < 26 ? (byte)0 : page[i];
			crc = (crc << 8) ^ table[(crc >> 24) ^ b];
		}
		return crc;
	}

	public static List<OggPage> ReadPages( ReadOnlySpan<byte> data, bool checkCrc = true )
	{
		var pages = new List<OggPage>();
		var pos = 0;
		while ( pos + 27 <= data.Length )
		{
			if ( !TryReadPage( data, pos, checkCrc, out var page ) )
			{
				var next = data[(pos + 1)..].IndexOf( "OggS"u8 );
				if ( next < 0 ) break;
				pos += 1 + next;
				continue;
			}
			pages.Add( page );
			pos = page.Offset + page.Length;
		}
		return pages;
	}

	static bool TryReadPage( ReadOnlySpan<byte> data, int offset, bool checkCrc, out OggPage page )
	{
		page = default;
		var h = data[offset..];
		if ( h.Length < 27 || !h[..4].SequenceEqual( "OggS"u8 ) || h[4] != 0 ) return false;
		int segments = h[26];
		if ( h.Length < 27 + segments ) return false;
		var body = 0;
		for ( var i = 0; i < segments; i++ ) body += h[27 + i];
		var length = 27 + segments + body;
		if ( h.Length < length ) return false;
		if ( checkCrc && Crc( h[..length] ) != BinaryPrimitives.ReadUInt32LittleEndian( h[22..] ) ) return false;
		page = new OggPage( offset, length, BinaryPrimitives.ReadInt64LittleEndian( h[6..] ), BinaryPrimitives.ReadUInt32LittleEndian( h[14..] ),
			BinaryPrimitives.ReadUInt32LittleEndian( h[18..] ), h[5], (byte)segments );
		return true;
	}

	// RFC 3533 §4: a beginning-of-stream page after any other page opens the next link; other serials multiplexed into a link stay inside it.
	public static List<(int First, int End)> SplitChain( List<OggPage> pages )
	{
		var links = new List<(int, int)>();
		var start = 0;
		var sawOther = false;
		for ( var i = 0; i < pages.Count; i++ )
		{
			if ( !pages[i].FirstPage ) { sawOther = true; continue; }
			if ( !sawOther ) continue;
			links.Add( (start, i) );
			start = i;
			sawOther = false;
		}
		if ( pages.Count > 0 ) links.Add( (start, pages.Count) );
		return links;
	}
}

// As libogg does: a page whose sequence number isn't the next one is a hole, which loses the packet in progress and flags the next (AfterHole).
internal sealed class OggStreamReader
{
	readonly ReadOnlyMemory<byte> _data;
	readonly List<OggPage> _all;
	readonly int[] _pages;
	readonly int _maxPacket;

	int _page;
	int _segment;
	int _offset;
	bool _entered;
	bool _haveSequence;
	uint _expected;

	bool _partial;
	int _packetPage, _packetSegment;
	int _pageStart;
	byte[] _buffer = [];
	int _buffered;
	bool _hole;

	public OggStreamReader( ReadOnlyMemory<byte> data, List<OggPage> all, int[] pages, int maxPacket )
	{
		_data = data;
		_all = all;
		_pages = pages;
		_maxPacket = Math.Max( 1, maxPacket );
	}

	public bool AfterHole { get; private set; }

	public (int Page, int Segment) PacketStart { get; private set; }

	public int PacketEndPage { get; private set; }

	public void Seek( int page, int segment )
	{
		_page = page;
		_segment = segment;
		_partial = false;
		_buffered = 0;
		_hole = false;
		_entered = true;
		_haveSequence = false;
		if ( page >= _pages.Length ) return;
		var p = _all[_pages[page]];
		_haveSequence = true;
		_expected = p.Sequence + 1;
		var table = _data.Span.Slice( p.SegmentTable, p.Segments );
		_offset = p.Body;
		for ( var i = 0; i < segment && i < table.Length; i++ ) _offset += table[i];
	}

	// The span is valid until the next call.
	public bool TryNext( out ReadOnlySpan<byte> packet )
	{
		packet = default;
		var data = _data.Span;
		while ( _page < _pages.Length )
		{
			var p = _all[_pages[_page]];
			var table = data.Slice( p.SegmentTable, p.Segments );
			if ( !_entered )
			{
				_entered = true;
				_offset = p.Body;
				if ( _haveSequence && p.Sequence != _expected )
				{
					_partial = false;
					_buffered = 0;
					_hole = true;
				}
				_haveSequence = true;
				_expected = p.Sequence + 1;
				if ( p.Continued && !_partial )
				{
					while ( _segment < p.Segments )
					{
						int lace = table[_segment++];
						_offset += lace;
						if ( lace < 255 ) break;
					}
				}
				if ( _partial ) _pageStart = _offset;
			}

			while ( _segment < p.Segments )
			{
				if ( !_partial )
				{
					_partial = true;
					_packetPage = _page;
					_packetSegment = _segment;
					_pageStart = _offset;
					_buffered = 0;
				}
				int lace = table[_segment++];
				_offset += lace;
				if ( lace == 255 ) continue;

				_partial = false;
				PacketStart = (_packetPage, _packetSegment);
				PacketEndPage = _page;
				AfterHole = _hole;
				_hole = false;
				var here = data[_pageStart.._offset];
				if ( _buffered == 0 )
				{
					packet = here.Length > _maxPacket ? here[.._maxPacket] : here;
				}
				else
				{
					Append( here );
					packet = _buffer.AsSpan( 0, _buffered );
				}
				if ( _segment >= p.Segments ) NextPage();
				return true;
			}
			if ( _partial ) Append( data[_pageStart.._offset] );
			NextPage();
		}
		return false;
	}

	void NextPage()
	{
		_page++;
		_segment = 0;
		_entered = false;
	}

	void Append( ReadOnlySpan<byte> bytes )
	{
		var take = Math.Min( bytes.Length, _maxPacket - _buffered );
		if ( take <= 0 ) return;
		if ( _buffered + take > _buffer.Length ) Array.Resize( ref _buffer, (int)Math.Min( _maxPacket, Math.Max( (long)_buffer.Length * 2, _buffered + take ) ) );
		bytes[..take].CopyTo( _buffer.AsSpan( _buffered ) );
		_buffered += take;
	}
}

internal sealed class OggPacketReader
{
	readonly ReadOnlyMemory<byte> _data;
	readonly List<OggPage> _pages;
	readonly uint _serial;
	int _page;
	int _segment;
	byte[] _packet = new byte[4096];

	public OggPacketReader( ReadOnlyMemory<byte> data, List<OggPage> pages, uint serial, int startPage = 0, bool skipContinued = false )
	{
		_data = data;
		_pages = pages;
		_serial = serial;
		Reset( startPage, skipContinued );
	}

	public int PageIndex => _page;

	public (int Page, int Segment) Position => (_page, _segment);

	public void SeekTo( (int Page, int Segment) position )
	{
		_page = position.Page;
		_segment = position.Segment;
	}

	public void Reset( int page, bool skipContinued )
	{
		_page = page;
		_segment = 0;
		while ( _page < _pages.Count && _pages[_page].Serial != _serial ) _page++;
		// A packet continued from the page before this one can't be completed: drop its tail.
		if ( skipContinued && _page < _pages.Count && _pages[_page].Continued )
		{
			var p = _pages[_page];
			var table = _data.Span.Slice( p.SegmentTable, p.Segments );
			while ( _segment < p.Segments && table[_segment] == 255 ) _segment++;
			if ( _segment < p.Segments ) _segment++;
			else { _page++; _segment = 0; }
		}
	}

	// The span is valid until the next call.
	public bool TryNext( out ReadOnlySpan<byte> packet )
	{
		packet = default;
		var length = 0;
		var data = _data.Span;
		while ( _page < _pages.Count )
		{
			var p = _pages[_page];
			if ( p.Serial != _serial ) { _page++; _segment = 0; continue; }

			var table = data.Slice( p.SegmentTable, p.Segments );
			var offset = p.Body;
			for ( var i = 0; i < _segment; i++ ) offset += table[i];

			while ( _segment < p.Segments )
			{
				int lace = table[_segment++];
				if ( length + lace > _packet.Length ) Array.Resize( ref _packet, Math.Max( _packet.Length * 2, length + lace ) );
				data.Slice( offset, lace ).CopyTo( _packet.AsSpan( length ) );
				length += lace;
				offset += lace;
				if ( lace < 255 )
				{
					if ( _segment >= p.Segments ) { _page++; _segment = 0; }
					packet = _packet.AsSpan( 0, length );
					return true;
				}
			}
			_page++;
			_segment = 0;
		}
		return false;
	}
}

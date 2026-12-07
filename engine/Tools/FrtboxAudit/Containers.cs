using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Frtbox.Audit;

// A source owns nothing; whoever opened the file closes it.
abstract class Source
{
	public abstract long Length { get; }

	public abstract int Read( long offset, Span<byte> buffer );


	public Stream Open() => new SourceStream( this );

	public Source Slice( long offset, long length ) => new SliceSource( this, offset, length );

	public byte[] ReadAt( long offset, int count )
	{
		var b = new byte[(int)Math.Clamp( Math.Min( count, Length - offset ), 0, int.MaxValue )];
		int n = Read( offset, b );
		return n == b.Length ? b : b[..n];
	}

	public uint UInt32( long offset ) => ReadAt( offset, 4 ) is { Length: 4 } b ? BinaryPrimitives.ReadUInt32LittleEndian( b ) : throw new EndOfStreamException();

	public ulong UInt64( long offset ) => ReadAt( offset, 8 ) is { Length: 8 } b ? BinaryPrimitives.ReadUInt64LittleEndian( b ) : throw new EndOfStreamException();
}

sealed class FileSource( SafeFileHandle handle, long length ) : Source
{
	public override long Length => length;

	public override int Read( long offset, Span<byte> buffer )
	{
		if ( offset >= length ) return 0;
		var span = buffer[..(int)Math.Min( buffer.Length, length - offset )];
		int total = 0;
		while ( total < span.Length )
		{
			int n = RandomAccess.Read( handle, span[total..], offset + total );
			if ( n <= 0 ) break;
			total += n;
		}
		return total;
	}
}

sealed class Unpacked( Source source, SafeFileHandle? file ) : IDisposable
{
	public Source Source => source;

	public void Dispose() => file?.Dispose();
}

sealed class ArraySource( byte[] data, int length ) : Source
{
	public override long Length => length;

	public override int Read( long offset, Span<byte> buffer )
	{
		if ( offset >= length ) return 0;
		int n = (int)Math.Min( buffer.Length, length - offset );
		data.AsSpan( (int)offset, n ).CopyTo( buffer );
		return n;
	}
}

sealed class SliceSource( Source parent, long start, long length ) : Source
{
	public override long Length => length;

	public override int Read( long offset, Span<byte> buffer ) =>
		offset >= length ? 0 : parent.Read( start + offset, buffer[..(int)Math.Min( buffer.Length, length - offset )] );
}

sealed class SourceStream( Source source ) : Stream
{
	long position;

	public override bool CanRead => true;
	public override bool CanSeek => true;
	public override bool CanWrite => false;
	public override long Length => source.Length;
	public override long Position { get => position; set => position = value >= 0 ? value : throw new ArgumentOutOfRangeException( nameof( value ) ); }

	public override int Read( Span<byte> buffer )
	{
		int n = source.Read( position, buffer );
		position += n;
		return n;
	}

	public override int Read( byte[] buffer, int offset, int count ) => Read( buffer.AsSpan( offset, count ) );

	public override long Seek( long offset, SeekOrigin origin ) => Position = origin switch
	{
		SeekOrigin.Begin => offset,
		SeekOrigin.Current => position + offset,
		_ => source.Length + offset,
	};

	public override void Flush() { }
	public override void SetLength( long value ) => throw new NotSupportedException();
	public override void Write( byte[] buffer, int offset, int count ) => throw new NotSupportedException();
}

sealed class OpaqueException( string message ) : Exception( message );

static class Scan
{
	public static List<long>[] Find( Source s, int max, params byte[][] needles )
	{
		var found = needles.Select( _ => new List<long>() ).ToArray();
		int overlap = needles.Max( n => n.Length ) - 1;
		var buffer = ArrayPool<byte>.Shared.Rent( 1 << 20 );
		try
		{
			for ( long pos = 0; pos < s.Length; )
			{
				int n = s.Read( pos, buffer );
				bool last = pos + n >= s.Length;
				// A match starting in the overlap is found again in the next chunk, so it is taken there.
				int step = last ? n : n - overlap;
				var span = buffer.AsSpan( 0, n );
				for ( int k = 0; k < needles.Length; k++ )
					for ( int i = 0, j; found[k].Count < max && ( j = span[i..].IndexOf( needles[k] ) ) >= 0 && i + j < step; i += j + 1 )
						found[k].Add( pos + i + j );
				if ( last || step <= 0 ) break;
				pos += step;
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return( buffer );
		}
		return found;
	}
}


// Format: dotnet/runtime, src/installer/managed/Microsoft.NET.HostModel/Bundle and src/native/corehost/bundle.
static class DotnetBundle
{
	// Kept as text so the audit's own binary does not carry it and look like a bundle host.
	public static readonly byte[] Signature = Convert.FromHexString( "8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae" );

	public sealed record Entry( string Path, long Offset, long Size, long CompressedSize );

	public sealed record Manifest( long Start, long End, List<Entry> Entries );

	public static Manifest? Find( Source s, IEnumerable<long> signatures, int maxEntries )
	{
		foreach ( long at in signatures )
		{
			if ( at < 8 ) continue;
			long offset = (long)s.UInt64( at - 8 );
			if ( offset == 0 ) continue;
			if ( offset < 0 || offset >= s.Length )
				throw new OpaqueException( $".NET single-file bundle marker pointing outside the file (offset {offset}); its embedded files cannot be found" );
			try { return Parse( s, offset, maxEntries ); }
			catch ( Exception e ) when ( e is EndOfStreamException or InvalidDataException or DecoderFallbackException or OverflowException or FormatException )
			{
				throw new OpaqueException( $".NET single-file bundle whose manifest the audit cannot read ({e.Message}); its embedded files cannot be audited" );
			}
		}
		return null;
	}

	static Manifest Parse( Source s, long offset, int maxEntries )
	{
		using var r = new BinaryReader( s.Slice( offset, s.Length - offset ).Open() );
		uint major = r.ReadUInt32();
		r.ReadUInt32();
		if ( major is not ( 1 or 2 or 6 ) ) throw new InvalidDataException( $"manifest format {major}" );
		int count = r.ReadInt32();
		if ( count < 0 || count > maxEntries ) throw new InvalidDataException( $"{count} files" );
		ReadString( r, 1024 ); // bundle id
		if ( major >= 2 && r.ReadBytes( 40 ).Length != 40 ) throw new EndOfStreamException(); // deps.json and runtimeconfig.json locations, flags

		var entries = new List<Entry>( count );
		long start = offset;
		for ( int i = 0; i < count; i++ )
		{
			long o = r.ReadInt64(), size = r.ReadInt64(), compressed = major >= 6 ? r.ReadInt64() : 0;
			byte type = r.ReadByte();
			var path = ReadString( r, 4096 );
			long stored = compressed > 0 ? compressed : size;
			if ( o < 0 || size < 0 || compressed < 0 || o > offset - stored || type > 5 || path.Length == 0 ) throw new InvalidDataException( $"file {i} is out of range" );
			entries.Add( new Entry( path, o, size, compressed ) );
			start = Math.Min( start, o );
		}
		return new Manifest( start, offset + r.BaseStream.Position, entries );
	}

	static string ReadString( BinaryReader r, int max )
	{
		int length = r.Read7BitEncodedInt();
		if ( length < 0 || length > max ) throw new InvalidDataException( $"a {length}-byte name" );
		var bytes = r.ReadBytes( length );
		if ( bytes.Length != length ) throw new EndOfStreamException();
		return new UTF8Encoding( false, true ).GetString( bytes );
	}
}

static class TarLocator
{
	public const int MagicOffset = 257;

	public static bool IsHeader( Source s, long at ) => at >= 0 && at <= s.Length - 512 && IsHeader( s.ReadAt( at, 512 ) );

	static bool IsHeader( byte[] h )
	{
		if ( h.Length < 512 || !h.AsSpan( MagicOffset, 5 ).SequenceEqual( "ustar"u8 ) ) return false;
		long sum = 0;
		for ( int i = 0; i < 512; i++ ) sum += i is >= 148 and < 156 ? ' ' : h[i];
		var field = Encoding.ASCII.GetString( h, 148, 8 ).Trim( ' ', '\0' );
		return field.Length is > 0 and <= 7 && field.All( c => c is >= '0' and <= '7' ) && Convert.ToInt64( field, 8 ) == sum;
	}

	public static long End( Source s, long at, int maxEntries )
	{
		long pos = at;
		for ( int n = 0; n <= maxEntries && pos <= s.Length - 512; n++ )
		{
			var h = s.ReadAt( pos, 512 );
			if ( h.All( b => b == 0 ) ) return Math.Min( s.Length, pos + 1024 );
			if ( !IsHeader( h ) ) return pos;
			pos += 512 + ( ( Size( h ) + 511 ) & ~511L );
		}
		return Math.Min( pos, s.Length );
	}

	// GNU writes sizes past 8 GiB in base-256, marked by the top bit.
	static long Size( byte[] h )
	{
		if ( ( h[124] & 0x80 ) != 0 )
		{
			long v = 0;
			for ( int i = 125; i < 136; i++ ) v = ( v << 8 ) | h[i];
			return v;
		}
		var field = Encoding.ASCII.GetString( h, 124, 12 ).Trim( ' ', '\0' );
		return field.Length > 0 && field.All( c => c is >= '0' and <= '7' ) ? Convert.ToInt64( field, 8 ) : 0;
	}
}

sealed record ExecutableImage( long End, bool Managed = false )
{
	public static ExecutableImage? Read( Source s, string? format )
	{
		try
		{
			return format switch { "PE" => Pe( s ), "ELF" => Elf( s ), _ => null };
		}
		catch ( Exception e ) when ( e is EndOfStreamException or OverflowException )
		{
			return null;
		}
	}

	static ushort U16( Source s, long at ) => s.ReadAt( at, 2 ) is { Length: 2 } b ? BinaryPrimitives.ReadUInt16LittleEndian( b ) : throw new EndOfStreamException();

	static ExecutableImage? Pe( Source s )
	{
		long pe = s.UInt32( 0x3C );
		if ( s.UInt32( pe ) != 0x00004550 ) return null;
		int sections = U16( s, pe + 6 );
		long table = pe + 24 + U16( s, pe + 20 );
		if ( sections > 96 || table + 40L * sections > s.Length ) return null;
		long end = table + 40L * sections;
		for ( int i = 0; i < sections; i++ )
		{
			long h = table + 40L * i;
			long size = s.UInt32( h + 16 ), at = s.UInt32( h + 20 );
			if ( size > 0 ) end = Math.Max( end, at + size );
		}
		return new ExecutableImage( Math.Min( end, s.Length ), HasCliHeader( s, pe ) );
	}

	static bool HasCliHeader( Source s, long pe )
	{
		long optional = pe + 24;
		int magic = U16( s, optional );
		if ( magic is not ( 0x10B or 0x20B ) ) return false;
		long count = s.UInt32( optional + ( magic == 0x20B ? 108 : 92 ) );
		if ( count <= 14 ) return false;
		long directory = optional + ( magic == 0x20B ? 112 : 96 ) + 14 * 8;
		return s.UInt32( directory ) != 0 && s.UInt32( directory + 4 ) != 0;
	}

	static ExecutableImage? Elf( Source s )
	{
		var ident = s.ReadAt( 0, 6 );
		if ( ident.Length < 6 || ident[5] != 1 ) return null; // little-endian only
		bool wide = ident[4] == 2;
		if ( !wide && ident[4] != 1 ) return null;
		long Word( long at ) => wide ? checked( (long)s.UInt64( at ) ) : s.UInt32( at );

		long phoff = Word( wide ? 0x20 : 0x1C ), shoff = Word( wide ? 0x28 : 0x20 );
		int phsize = U16( s, wide ? 0x36 : 0x2A ), phnum = U16( s, wide ? 0x38 : 0x2C );
		int shsize = U16( s, wide ? 0x3A : 0x2E ), shnum = U16( s, wide ? 0x3C : 0x30 ), strndx = U16( s, wide ? 0x3E : 0x32 );
		if ( phnum > 0 && ( phsize < ( wide ? 56 : 32 ) || phoff < 0 || phoff + (long)phsize * phnum > s.Length ) ) return null;
		if ( shnum > 0 && ( shsize < ( wide ? 64 : 40 ) || shoff < 0 || shoff + (long)shsize * shnum > s.Length || strndx >= shnum ) ) return null;

		long end = Math.Max( wide ? 64 : 52, Math.Max( phoff + (long)phsize * phnum, shoff + (long)shsize * shnum ) );
		for ( int i = 0; i < phnum; i++ )
		{
			long h = phoff + (long)phsize * i;
			end = Math.Max( end, Word( h + ( wide ? 8 : 4 ) ) + Word( h + ( wide ? 0x20 : 0x10 ) ) );
		}

		for ( int i = 0; i < shnum; i++ )
		{
			long h = shoff + (long)shsize * i;
			uint type = s.UInt32( h + 4 );
			long at = Word( h + ( wide ? 0x18 : 0x10 ) ), size = Word( h + ( wide ? 0x20 : 0x14 ) );
			if ( type != 8 ) end = Math.Max( end, at + size ); // SHT_NOBITS takes no room in the file
		}
		return new ExecutableImage( Math.Min( end, s.Length ) );
	}
}

static class ZipLocator
{
	public static readonly byte[] EndRecordMagic = [0x50, 0x4B, 0x05, 0x06];
	const uint Zip64Locator = 0x07064B50, Zip64Record = 0x06064B50, CentralHeader = 0x02014B50;

	// 64 KiB is the longest comment an end record allows.
	public static (long Start, long End)? Find( Source s )
	{
		int tail = (int)Math.Min( s.Length, 0xFFFF + 22 );
		var buffer = s.ReadAt( s.Length - tail, tail );
		long baseOffset = s.Length - buffer.Length;
		for ( int i = buffer.Length - 22; i >= 0; i-- )
			if ( buffer.AsSpan( i, 4 ).SequenceEqual( EndRecordMagic ) && At( s, baseOffset + i ) is { } zip ) return zip;
		return null;
	}

	public static (long Start, long End)? At( Source s, long eocd )
	{
		try
		{
			var rec = s.ReadAt( eocd, 22 );
			if ( rec.Length < 22 || !rec.AsSpan( 0, 4 ).SequenceEqual( EndRecordMagic ) ) return null;
			ushort entries = BinaryPrimitives.ReadUInt16LittleEndian( rec.AsSpan( 10 ) );
			uint cdSize = BinaryPrimitives.ReadUInt32LittleEndian( rec.AsSpan( 12 ) ), cdOffset = BinaryPrimitives.ReadUInt32LittleEndian( rec.AsSpan( 16 ) );
			long end = eocd + 22 + BinaryPrimitives.ReadUInt16LittleEndian( rec.AsSpan( 20 ) );
			if ( end > s.Length ) return null;

			long start, cdStart;
			long locator = eocd - 20, record = locator - 56;
			if ( record >= 0 && s.UInt32( locator ) == Zip64Locator && s.UInt32( record ) == Zip64Record )
			{
				// Zip64 (some tools write it for small zips too): the locator points at the zip64 record, relative to the zip's start.
				start = record - (long)s.UInt64( locator + 8 );
				cdStart = start + (long)s.UInt64( record + 48 );
			}
			else
			{
				if ( entries == 0 || cdSize == uint.MaxValue || cdOffset == uint.MaxValue ) return null;
				cdStart = eocd - cdSize;
				start = cdStart - cdOffset;
			}
			if ( start < 0 || cdStart < start || cdStart >= eocd || s.UInt32( cdStart ) != CentralHeader ) return null;
			return (start, end);
		}
		catch ( EndOfStreamException )
		{
			return null;
		}
	}
}

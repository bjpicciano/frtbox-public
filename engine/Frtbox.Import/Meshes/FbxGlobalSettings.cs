using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Frtbox.Import.Meshes;

// ufbx applies the file's unit without saying what it was; s&box doesn't apply it, so it is read here to take it back out.
public static class FbxGlobalSettings
{
	public static double UnitScaleFactor( ReadOnlySpan<byte> file )
	{
		try
		{
			return (IsBinary( file ) ? ReadBinary( file, "UnitScaleFactor" ) : ReadAscii( file, "UnitScaleFactor" )) is { } v && v > 0 ? v : 1;
		}
		catch ( Exception e ) when ( e is ArgumentOutOfRangeException or IndexOutOfRangeException or FormatException )
		{
			return 1;
		}
	}

	public static float FrameRate( ReadOnlySpan<byte> file )
	{
		try
		{
			bool binary = IsBinary( file );
			double? mode = binary ? ReadBinary( file, "TimeMode" ) : ReadAscii( file, "TimeMode" );
			double? custom = binary ? ReadBinary( file, "CustomFrameRate" ) : ReadAscii( file, "CustomFrameRate" );
			// FBX SDK's EMode order.
			float rate = (int)(mode ?? 0) switch
			{
				1 => 120,
				2 => 100,
				3 => 60,
				4 => 50,
				5 => 48,
				6 or 7 => 30,
				8 or 9 => 29.97f,
				10 => 25,
				11 => 24,
				12 => 1000,
				13 => 23.976f,
				14 => (float)(custom ?? 30),
				15 => 96,
				16 => 72,
				17 => 59.94f,
				18 => 119.88f,
				_ => 30,
			};
			return rate > 0 && rate <= 1000 ? rate : 30;
		}
		catch ( Exception e ) when ( e is ArgumentOutOfRangeException or IndexOutOfRangeException or FormatException )
		{
			return 30;
		}
	}

	static ReadOnlySpan<byte> Magic => "Kaydara FBX Binary  \0"u8;

	static bool IsBinary( ReadOnlySpan<byte> file ) => file.Length > 27 && file[..Magic.Length].SequenceEqual( Magic );

	static double? ReadBinary( ReadOnlySpan<byte> file, string name )
	{
		uint version = BinaryPrimitives.ReadUInt32LittleEndian( file[23..] );
		bool wide = version >= 7500;
		int header = wide ? 25 : 13;
		long offset = 27;
		while ( offset + header <= file.Length )
		{
			var (end, propCount, propLength, nodeName, propsAt) = Node( file, offset, wide );
			if ( end == 0 ) break;
			if ( nodeName == "GlobalSettings" )
			{
				long child = propsAt + propLength;
				while ( child + header <= end )
				{
					var c = Node( file, child, wide );
					if ( c.End == 0 ) break;
					if ( c.Name == "Properties70" )
					{
						long p = c.PropsAt + c.PropLength;
						while ( p + header <= c.End )
						{
							var prop = Node( file, p, wide );
							if ( prop.End == 0 ) break;
							if ( prop.Name == "P" && Property( file, prop.PropsAt, prop.PropCount, name ) is { } v ) return v;
							p = prop.End;
						}
					}
					child = c.End;
				}
				return null;
			}
			offset = end;
		}
		return null;
	}

	static (long End, long PropCount, long PropLength, string Name, long PropsAt) Node( ReadOnlySpan<byte> file, long at, bool wide )
	{
		int o = (int)at;
		long end, count, length;
		if ( wide )
		{
			end = (long)BinaryPrimitives.ReadUInt64LittleEndian( file[o..] );
			count = (long)BinaryPrimitives.ReadUInt64LittleEndian( file[(o + 8)..] );
			length = (long)BinaryPrimitives.ReadUInt64LittleEndian( file[(o + 16)..] );
			o += 24;
		}
		else
		{
			end = BinaryPrimitives.ReadUInt32LittleEndian( file[o..] );
			count = BinaryPrimitives.ReadUInt32LittleEndian( file[(o + 4)..] );
			length = BinaryPrimitives.ReadUInt32LittleEndian( file[(o + 8)..] );
			o += 12;
		}
		int nameLength = file[o];
		var nodeName = Encoding.ASCII.GetString( file.Slice( o + 1, nameLength ) );
		return (end, count, length, nodeName, o + 1 + nameLength);
	}

	static double? Property( ReadOnlySpan<byte> file, long at, long count, string name )
	{
		int o = (int)at;
		for ( int i = 0; i < count; i++ )
		{
			char type = (char)file[o++];
			switch ( type )
			{
				case 'S' or 'R':
					int length = (int)BinaryPrimitives.ReadUInt32LittleEndian( file[o..] );
					if ( i == 0 && Encoding.UTF8.GetString( file.Slice( o + 4, length ) ) != name ) return null;
					o += 4 + length;
					break;
				case 'D': if ( i >= 4 ) return BinaryPrimitives.ReadDoubleLittleEndian( file[o..] ); o += 8; break;
				case 'F': if ( i >= 4 ) return BinaryPrimitives.ReadSingleLittleEndian( file[o..] ); o += 4; break;
				case 'I': if ( i >= 4 ) return BinaryPrimitives.ReadInt32LittleEndian( file[o..] ); o += 4; break;
				case 'L': if ( i >= 4 ) return BinaryPrimitives.ReadInt64LittleEndian( file[o..] ); o += 8; break;
				case 'Y': o += 2; break;
				case 'C': o += 1; break;
				default: return null; // arrays don't appear in P records
			}
		}
		return null;
	}

	static double? ReadAscii( ReadOnlySpan<byte> file, string name )
	{
		var text = Encoding.UTF8.GetString( file );
		var m = Regex.Match( text, $"P:\\s*\"{Regex.Escape( name )}\"\\s*,[^\\n]*?,\\s*([-+0-9.eE]+)\\s*$", RegexOptions.Multiline );
		return m.Success && double.TryParse( m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : null;
	}
}

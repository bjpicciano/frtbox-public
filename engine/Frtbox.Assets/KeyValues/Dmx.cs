using System.Globalization;
using System.Text;

namespace Frtbox.Assets.KeyValues;

public sealed class DmxDocument( string encoding, int encodingVersion, string format, int formatVersion, List<KVObject> elements )
{
	public string Encoding { get; } = encoding;
	public int EncodingVersion { get; } = encodingVersion;
	public string Format { get; } = format;
	public int FormatVersion { get; } = formatVersion;

	public List<KVObject> Elements { get; } = elements;

	public KVObject? Root => Elements.Count > 0 ? Elements[0] : null;
}

public static class DmxTextReader
{
	public static bool IsDmx( ReadOnlySpan<char> text ) => text.TrimStart( TextLayout.ByteOrderMark ).TrimStart().StartsWith( "<!-- dmx" );

	public static DmxDocument Parse( string text ) => new Parser( text ).ReadDocument();

	sealed class Parser( string s )
	{
		int pos;
		int depth;

		public DmxDocument ReadDocument()
		{
			if ( s.Length > 0 && s[0] == TextLayout.ByteOrderMark ) pos = 1;
			SkipTrivia();

			string encoding = "keyvalues2", format = "dmx";
			int encodingVersion = 1, formatVersion = 1;
			if ( string.CompareOrdinal( s, pos, "<!--", 0, 4 ) == 0 )
			{
				int end = s.IndexOf( "-->", pos, StringComparison.Ordinal );
				if ( end < 0 ) throw Error( "Unterminated header comment" );
				var words = s[(pos + 4)..end].Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				for ( int i = 0; i + 2 < words.Length; i++ )
				{
					if ( words[i] == "encoding" ) { encoding = words[i + 1]; int.TryParse( words[i + 2], out encodingVersion ); }
					if ( words[i] == "format" ) { format = words[i + 1]; int.TryParse( words[i + 2], out formatVersion ); }
				}
				pos = end + 3;
			}

			if ( !encoding.StartsWith( "keyvalues2", StringComparison.Ordinal ) )
				throw Error( $"DMX encoding '{encoding}' isn't text" );

			var elements = new List<KVObject>();
			while ( true )
			{
				SkipTrivia();
				if ( pos >= s.Length ) break;
				var type = ReadString();
				elements.Add( ReadElement( type ) );
			}

			return new DmxDocument( encoding, encodingVersion, format, formatVersion, elements );
		}

		KVObject ReadElement( string type )
		{
			if ( ++depth > 256 ) throw Error( "Nesting is too deep" );
			Expect( '{' );
			var obj = new KVObject();
			obj.Add( "_class", new KVString( type ) );
			while ( true )
			{
				SkipTrivia();
				if ( pos >= s.Length ) throw Error( "Unterminated element" );
				if ( s[pos] == '}' ) { pos++; break; }

				var name = ReadString();
				SkipTrivia();
				var attributeType = ReadString();
				SkipTrivia();

				KVValue value;
				if ( pos < s.Length && s[pos] == '{' ) value = ReadElement( attributeType );
				else if ( pos < s.Length && s[pos] == '[' ) value = ReadArray( attributeType );
				else value = Convert( attributeType, ReadString() );

				obj.Add( name, value );
			}
			depth--;
			return obj;
		}

		KVArray ReadArray( string type )
		{
			Expect( '[' );
			var itemType = type.EndsWith( "_array", StringComparison.Ordinal ) ? type[..^6] : type;
			var array = new KVArray();
			while ( true )
			{
				SkipTrivia();
				if ( pos >= s.Length ) throw Error( "Unterminated array" );
				if ( s[pos] == ']' ) { pos++; break; }
				if ( s[pos] == ',' ) { pos++; continue; }

				var text = ReadString();
				SkipTrivia();
				if ( pos < s.Length && s[pos] == '{' ) array.Add( ReadElement( text ) );
				else array.Add( Convert( itemType, text ) );
			}
			return array;
		}

		static KVValue Convert( string type, string text )
		{
			switch ( type )
			{
				case "string": return new KVString( text );
				case "int":
					return long.TryParse( text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l ) ? new KVInt( l ) : new KVString( text );
				case "float" or "time":
					return double.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d ) ? new KVDouble( d, text ) : new KVString( text );
				case "bool":
					return new KVBool( text.Trim() is "1" or "true" );
				case "vector2" or "vector3" or "vector4" or "color" or "qangle" or "quaternion" or "matrix":
					{
						var parts = text.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
						var array = new KVArray();
						foreach ( var part in parts )
						{
							if ( !double.TryParse( part, NumberStyles.Float, CultureInfo.InvariantCulture, out var n ) ) return new KVString( text ) { Flags = type };
							array.Add( new KVDouble( n, part ) );
						}
						return array;
					}
				default:
					return new KVString( text ) { Flags = type };
			}
		}

		void Expect( char c )
		{
			SkipTrivia();
			if ( pos >= s.Length || s[pos] != c ) throw Error( $"Expected '{c}'" );
			pos++;
		}

		string ReadString()
		{
			SkipTrivia();
			if ( pos >= s.Length || s[pos] != '"' ) throw Error( "Expected a quoted string" );
			pos++;
			var sb = new StringBuilder();
			while ( true )
			{
				if ( pos >= s.Length ) throw Error( "Unterminated string" );
				char c = s[pos++];
				if ( c == '"' ) return sb.ToString();
				if ( c == '\\' && pos < s.Length )
				{
					char e = s[pos++];
					sb.Append( e switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => e } );
					continue;
				}
				sb.Append( c );
			}
		}

		void SkipTrivia()
		{
			while ( pos < s.Length )
			{
				char c = s[pos];
				if ( char.IsWhiteSpace( c ) || c == TextLayout.ByteOrderMark ) { pos++; continue; }
				if ( c == '/' && pos + 1 < s.Length && s[pos + 1] == '/' )
				{
					int end = s.IndexOf( '\n', pos );
					pos = end < 0 ? s.Length : end + 1;
					continue;
				}
				break;
			}
		}

		KVParseException Error( string message )
		{
			int line = 1, column = 1;
			for ( int i = 0; i < Math.Min( pos, s.Length ); i++ )
			{
				if ( s[i] == '\n' ) { line++; column = 1; }
				else column++;
			}
			return new KVParseException( message, line, column );
		}
	}
}

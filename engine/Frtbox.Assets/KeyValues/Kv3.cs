using System.Globalization;
using System.Text;

namespace Frtbox.Assets.KeyValues;

public sealed record Kv3Header( string Encoding, string EncodingVersion, string Format, string FormatVersion )
{
	public const string TextEncodingVersion = "e21c7f3c-8a33-41c5-9977-a76d3a32aa0d";
	public const string GenericFormatVersion = "7412167c-06e9-4698-aff2-e63eb59037e7";

	public static Kv3Header Generic { get; } = new( "text", TextEncodingVersion, "generic", GenericFormatVersion );

	public static Kv3Header? Parse( ReadOnlySpan<char> comment )
	{
		comment = comment.Trim();
		if ( !comment.StartsWith( "kv3" ) ) return null;

		string encoding = "text", encodingVersion = TextEncodingVersion, format = "generic", formatVersion = GenericFormatVersion;
		foreach ( var range in comment.Split( ' ' ) )
		{
			var part = comment[range];
			if ( part.StartsWith( "encoding:" ) ) Split( part["encoding:".Length..], ref encoding, ref encodingVersion );
			else if ( part.StartsWith( "format:" ) ) Split( part["format:".Length..], ref format, ref formatVersion );
		}

		return new Kv3Header( encoding, encodingVersion, format, formatVersion );

		static void Split( ReadOnlySpan<char> part, ref string name, ref string version )
		{
			var at = part.IndexOf( ":version{" );
			if ( at < 0 )
			{
				name = part.ToString();
				return;
			}

			name = part[..at].ToString();
			var rest = part[(at + ":version{".Length)..];
			var end = rest.IndexOf( '}' );
			version = (end >= 0 ? rest[..end] : rest).ToString();
		}
	}

	public override string ToString() => $"<!-- kv3 encoding:{Encoding}:version{{{EncodingVersion}}} format:{Format}:version{{{FormatVersion}}} -->";
}

public sealed class Kv3Document( Kv3Header? header, KVValue root ) : ISourceDocument
{
	public Kv3Header? Header { get; set; } = header;
	public KVValue Root { get; set; } = root;

	public string? SourceText { get; internal init; }
	public TextLayout Layout { get; set; } = TextLayout.Default;
	public FileStamp? Stamp { get; set; }

	public bool IsModified
	{
		get
		{
			if ( SourceText is null ) return true;
			if ( !Kv3Reader.TryParse( SourceText, out var original, out _ ) ) return true;
			return original!.Header != Header || Layout != TextLayout.Detect( SourceText ) || !original.Root.ContentEquals( Root );
		}
	}

	public string Write() => Kv3Writer.Write( this );

	public Kv3Document Clone() => new( Header, Root.Clone() ) { SourceText = SourceText, Layout = Layout, Stamp = Stamp };

	public KVObject? RootObject => Root as KVObject;
}

public sealed class KVParseException( string message, int line, int column ) : FormatException( $"{message} (line {line}, column {column})" )
{
	public int Line { get; } = line;
	public int Column { get; } = column;
	public string Reason { get; } = message;
}

public static class Kv3Reader
{
	const int MaxDepth = 512;

	public static Kv3Document Parse( string text ) => new Parser( text ).ReadDocument();

	public static Kv3Document ReadFile( string path )
	{
		var (text, stamp) = FileStamp.Read( path );
		var document = Parse( text );
		document.Stamp = stamp;
		return document;
	}

	public static bool TryParse( string text, out Kv3Document? document, out KVParseException? error )
	{
		try
		{
			document = Parse( text );
			error = null;
			return true;
		}
		catch ( KVParseException e )
		{
			document = null;
			error = e;
			return false;
		}
	}

	public static bool HasHeader( ReadOnlySpan<char> text ) => text.TrimStart( TextLayout.ByteOrderMark ).TrimStart().StartsWith( "<!-- kv3" );

	sealed class Parser( string s )
	{
		int pos;
		int depth;

		public Kv3Document ReadDocument()
		{
			if ( s.Length > 0 && s[0] == TextLayout.ByteOrderMark ) pos = 1;

			Kv3Header? header = null;
			SkipTrivia();
			while ( At( "<!--" ) )
			{
				int end = s.IndexOf( "-->", pos, StringComparison.Ordinal );
				if ( end < 0 ) throw Error( "Unterminated header comment" );
				header ??= Kv3Header.Parse( s.AsSpan( pos + 4, end - pos - 4 ) );
				pos = end + 3;
				SkipTrivia();
			}

			if ( pos >= s.Length ) throw Error( "No root value" );
			var root = ReadValue();
			SkipTrivia();
			if ( pos < s.Length ) throw Error( $"Unexpected '{s[pos]}' after the root value" );
			return new Kv3Document( header, root ) { SourceText = s, Layout = TextLayout.Detect( s ) };
		}

		bool At( string token ) => string.CompareOrdinal( s, pos, token, 0, token.Length ) == 0;

		void SkipTrivia()
		{
			while ( pos < s.Length )
			{
				char c = s[pos];
				if ( c is ' ' or '\t' or '\r' or '\n' or TextLayout.ByteOrderMark ) { pos++; continue; }
				if ( c == '/' && pos + 1 < s.Length )
				{
					if ( s[pos + 1] == '/' )
					{
						int end = s.IndexOf( '\n', pos );
						pos = end < 0 ? s.Length : end + 1;
						continue;
					}

					if ( s[pos + 1] == '*' )
					{
						int end = s.IndexOf( "*/", pos + 2, StringComparison.Ordinal );
						if ( end < 0 ) throw Error( "Unterminated block comment" );
						pos = end + 2;
						continue;
					}
				}

				break;
			}
		}

		KVValue ReadValue()
		{
			if ( pos >= s.Length ) throw Error( "Expected a value" );
			if ( ++depth > MaxDepth ) throw Error( "Nesting is too deep" );
			try
			{
				char c = s[pos];
				switch ( c )
				{
					case '{': return ReadObject();
					case '[': return ReadArray();
					case '"': return ReadStringValue();
					case '#' when pos + 1 < s.Length && s[pos + 1] == '[': return ReadBinary();
				}

				int start = pos;
				var word = ReadBareWord();
				if ( word.Length == 0 ) throw Error( $"Unexpected '{c}'" );

				if ( pos < s.Length && s[pos] == ':' )
				{
					pos++;
					var value = ReadValue();
					value.Flags = value.Flags is null ? word : $"{word}+{value.Flags}";
					return value;
				}

				return Scalar( word, start );
			}
			finally
			{
				depth--;
			}
		}

		KVValue Scalar( string word, int start )
		{
			switch ( word )
			{
				case "true": return new KVBool( true );
				case "false": return new KVBool( false );
				case "null": return new KVNull();
				case "inf" or "+inf": return new KVDouble( double.PositiveInfinity, word );
				case "-inf": return new KVDouble( double.NegativeInfinity, word );
				case "nan" or "-nan": return new KVDouble( double.NaN, word );
			}

			var digits = word.AsSpan().TrimStart( "+-" );
			if ( digits.StartsWith( "0x", StringComparison.OrdinalIgnoreCase ) && digits.Length > 2 )
			{
				if ( ulong.TryParse( digits[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex ) )
				{
					bool negative = word[0] == '-';
					if ( hex <= long.MaxValue ) return new KVInt( negative ? -(long)hex : (long)hex, word );
					return new KVDouble( negative ? -(double)hex : hex, word );
				}

				pos = start;
				throw Error( $"Bad hexadecimal number '{word}'" );
			}

			// Integers keep their spelling (+5, 007, -0); ones past 64 bits become doubles that still write as read.
			bool isInteger = word.AsSpan().IndexOfAny( ".eE" ) < 0;
			if ( isInteger && long.TryParse( word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l ) )
				return new KVInt( l, word );

			if ( double.TryParse( word, NumberStyles.Float, CultureInfo.InvariantCulture, out var d ) )
				return new KVDouble( d, word );

			pos = start;
			throw Error( $"Unknown value '{word}'" );
		}

		static bool IsDelimiter( char c ) => c is ' ' or '\t' or '\r' or '\n' or '=' or ',' or '[' or ']' or '{' or '}' or '"' or ':';

		string ReadBareWord()
		{
			int start = pos;
			while ( pos < s.Length && !IsDelimiter( s[pos] ) )
			{
				if ( s[pos] == '/' && pos + 1 < s.Length && s[pos + 1] is '/' or '*' ) break;
				pos++;
			}
			return s.Substring( start, pos - start );
		}

		KVObject ReadObject()
		{
			pos++;
			var obj = new KVObject();
			while ( true )
			{
				SkipTrivia();
				if ( pos >= s.Length ) throw Error( "Unterminated object" );
				if ( s[pos] == '}' ) { pos++; return obj; }
				if ( s[pos] == ',' ) { pos++; continue; }

				string key;
				if ( s[pos] == '"' ) key = ReadQuoted();
				else
				{
					key = ReadBareWord();
					if ( key.Length == 0 ) throw Error( $"Expected a key, found '{s[pos]}'" );
				}

				SkipTrivia();
				if ( pos >= s.Length || s[pos] != '=' ) throw Error( $"Expected '=' after key '{key}'" );
				pos++;
				SkipTrivia();
				obj.Properties.Add( new KVProperty( key, ReadValue() ) );
			}
		}

		KVArray ReadArray()
		{
			pos++;
			var array = new KVArray();
			while ( true )
			{
				SkipTrivia();
				if ( pos >= s.Length ) throw Error( "Unterminated array" );
				if ( s[pos] == ']' ) { pos++; return array; }
				if ( s[pos] == ',' ) { pos++; continue; }
				array.Items.Add( ReadValue() );
			}
		}

		KVString ReadStringValue()
		{
			if ( At( "\"\"\"" ) )
			{
				int start = pos + 3;
				int end = s.IndexOf( "\"\"\"", start, StringComparison.Ordinal );
				if ( end < 0 ) throw Error( "Unterminated multi-line string" );
				pos = end + 3;

				var content = s.AsSpan( start, end - start );
				if ( content.StartsWith( "\r\n" ) ) content = content[2..];
				else if ( content.StartsWith( "\n" ) ) content = content[1..];
				if ( content.EndsWith( "\r\n" ) ) content = content[..^2];
				else if ( content.EndsWith( "\n" ) ) content = content[..^1];

				return new KVString( content.ToString().Replace( "\r\n", "\n" ) ) { IsMultiline = true };
			}

			return new KVString( ReadQuoted() );
		}

		string ReadQuoted()
		{
			int start = ++pos;
			StringBuilder? sb = null;
			while ( true )
			{
				int next = s.AsSpan( pos ).IndexOfAny( '"', '\\' );
				if ( next < 0 )
				{
					pos = start - 1;
					throw Error( "Unterminated string" );
				}

				next += pos;
				if ( s[next] == '"' )
				{
					string result;
					if ( sb is null ) result = s.Substring( start, next - start );
					else result = sb.Append( s, pos, next - pos ).ToString();
					pos = next + 1;
					return result;
				}

				sb ??= new StringBuilder();
				sb.Append( s, pos, next - pos );
				if ( next + 1 >= s.Length ) throw Error( "Unterminated string" );

				char e = s[next + 1];
				switch ( e )
				{
					case 'n': sb.Append( '\n' ); break;
					case 't': sb.Append( '\t' ); break;
					case 'r': sb.Append( '\r' ); break;
					case '"': sb.Append( '"' ); break;
					case '\'': sb.Append( '\'' ); break;
					case '\\': sb.Append( '\\' ); break;
					// Anything else is kept as written, so Windows paths survive (the writer puts them back the same way).
					default: sb.Append( '\\' ).Append( e ); break;
				}

				pos = next + 2;
			}
		}

		KVBinary ReadBinary()
		{
			pos += 2;
			var bytes = new List<byte>();
			int nibbles = 0, current = 0;
			while ( true )
			{
				if ( pos >= s.Length ) throw Error( "Unterminated binary blob" );
				char c = s[pos++];
				if ( c == ']' ) break;
				if ( char.IsWhiteSpace( c ) ) continue;

				int v = HexValue( c );
				if ( v < 0 ) { pos--; throw Error( $"Bad hex digit '{c}' in binary blob" ); }
				current = (current << 4) | v;
				if ( ++nibbles == 2 )
				{
					bytes.Add( (byte)current );
					nibbles = current = 0;
				}
			}

			if ( nibbles != 0 ) throw Error( "Odd number of hex digits in binary blob" );
			return new KVBinary( [.. bytes] );
		}

		static int HexValue( char c ) => c switch
		{
			>= '0' and <= '9' => c - '0',
			>= 'a' and <= 'f' => c - 'a' + 10,
			>= 'A' and <= 'F' => c - 'A' + 10,
			_ => -1,
		};

		KVParseException Error( string message )
		{
			int line = 1, column = 1;
			int limit = Math.Min( pos, s.Length );
			for ( int i = 0; i < limit; i++ )
			{
				if ( s[i] == '\n' ) { line++; column = 1; }
				else column++;
			}
			return new KVParseException( message, line, column );
		}
	}
}

// The layout ModelDoc and the other Source 2 tools write.
public static class Kv3Writer
{
	public static string Write( Kv3Document document )
	{
		if ( document.SourceText is { } source && !document.IsModified ) return source;
		return WriteLayout( document );
	}

	public static string WriteLayout( Kv3Document document )
	{
		var sb = new StringBuilder();
		if ( document.Header is { } header ) sb.Append( header ).Append( '\n' );
		WriteValue( sb, document.Root, 0 );
		sb.Append( '\n' );
		return document.Layout.Apply( sb.ToString() );
	}

	public static string Write( KVValue root, Kv3Header? header = null ) => WriteLayout( new Kv3Document( header, root ) );

	static void Indent( StringBuilder sb, int depth ) => sb.Append( '\t', depth );

	static void WriteValue( StringBuilder sb, KVValue value, int depth )
	{
		if ( value.Flags is { } flags ) sb.Append( flags ).Append( ':' );

		switch ( value )
		{
			case KVObject obj:
				sb.Append( '{' ).Append( '\n' );
				foreach ( var p in obj.Properties )
				{
					Indent( sb, depth + 1 );
					WriteKey( sb, p.Key );
					sb.Append( " = " );
					if ( IsBlock( p.Value ) )
					{
						sb.Append( '\n' );
						Indent( sb, depth + 1 );
					}
					WriteValue( sb, p.Value, depth + 1 );
					sb.Append( '\n' );
				}
				Indent( sb, depth );
				sb.Append( '}' );
				break;

			case KVArray array when IsInline( array ):
				if ( array.Count == 0 )
				{
					sb.Append( "[  ]" );
					break;
				}
				sb.Append( "[ " );
				for ( int i = 0; i < array.Count; i++ )
				{
					if ( i > 0 ) sb.Append( ", " );
					WriteValue( sb, array[i], depth + 1 );
				}
				sb.Append( " ]" );
				break;

			case KVArray array:
				sb.Append( '[' ).Append( '\n' );
				foreach ( var item in array )
				{
					Indent( sb, depth + 1 );
					WriteValue( sb, item, depth + 1 );
					sb.Append( ',' ).Append( '\n' );
				}
				Indent( sb, depth );
				sb.Append( ']' );
				break;

			// A multi-line string can't hold its own terminator, and its line breaks become the file's on save (a CR would
			// be lost), so such values are written quoted instead.
			case KVString str when str.IsMultiline && !str.Value.Contains( "\"\"\"", StringComparison.Ordinal ) && !str.Value.Contains( '\r' ):
				sb.Append( "\"\"\"\n" ).Append( str.Value ).Append( "\n\"\"\"" );
				break;

			case KVString str:
				WriteQuoted( sb, str.Value );
				break;

			case KVBinary binary:
				sb.Append( "#[" );
				foreach ( var b in binary.Value ) sb.Append( ' ' ).Append( b.ToString( "X2", CultureInfo.InvariantCulture ) );
				sb.Append( " ]" );
				break;

			case KVNull:
				sb.Append( "null" );
				break;

			default:
				sb.Append( value.AsString() );
				break;
		}
	}

	// ModelDoc puts nested objects and multi-line arrays on the line after "key = ".
	static bool IsBlock( KVValue value ) => value.Flags is null && (value is KVObject || value is KVArray a && !IsInline( a ));

	static bool IsInline( KVArray array )
	{
		if ( array.Count > 4 ) return false;
		foreach ( var item in array )
			if ( item is not (KVInt or KVDouble or KVBool) || item.Flags is not null ) return false;
		return true;
	}

	static void WriteKey( StringBuilder sb, string key )
	{
		bool bare = key.Length > 0 && !char.IsAsciiDigit( key[0] );
		foreach ( var c in key )
		{
			if ( !char.IsAsciiLetterOrDigit( c ) && c != '_' )
			{
				bare = false;
				break;
			}
		}

		if ( bare ) sb.Append( key );
		else WriteQuoted( sb, key );
	}

	static bool IsEscapeLetter( char c ) => c is 'n' or 't' or 'r' or '"' or '\'' or '\\' or '\n' or '\t' or '\r';

	static void WriteQuoted( StringBuilder sb, string value )
	{
		sb.Append( '"' );
		for ( int i = 0; i < value.Length; i++ )
		{
			char c = value[i];
			switch ( c )
			{
				case '"': sb.Append( "\\\"" ); break;
				case '\'': sb.Append( "\\'" ); break;
				// A lone backslash (materials\sky) reads back as itself, so it is written as one; only a backslash that
				// would start an escape, or end the string, is doubled.
				case '\\' when i + 1 < value.Length && !IsEscapeLetter( value[i + 1] ): sb.Append( '\\' ); break;
				case '\\': sb.Append( "\\\\" ); break;
				case '\n': sb.Append( "\\n" ); break;
				case '\t': sb.Append( "\\t" ); break;
				case '\r': sb.Append( "\\r" ); break;
				default: sb.Append( c ); break;
			}
		}
		sb.Append( '"' );
	}
}

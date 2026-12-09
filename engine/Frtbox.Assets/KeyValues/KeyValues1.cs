using System.Text;

namespace Frtbox.Assets.KeyValues;

public sealed class KeyValues1Document( KVObject root ) : ISourceDocument
{
	public KVObject Root { get; set; } = root;
	public string? SourceText { get; internal init; }
	public TextLayout Layout { get; set; } = TextLayout.Default;
	public FileStamp? Stamp { get; set; }

	public bool IsModified => SourceText is null || Layout != TextLayout.Detect( SourceText ) || !KeyValues1Reader.TryParse( SourceText, out var original, out _ ) || !original!.ContentEquals( Root );

	public string Write() => KeyValues1Writer.Write( this );
}

// Quoted strings keep backslashes literally, as the material compiler does.
public static class KeyValues1Reader
{
	const int MaxDepth = 256;

	public static KVObject Parse( string text ) => new Parser( text ).ReadRoot();

	public static KeyValues1Document ReadDocument( string text ) => new( Parse( text ) ) { SourceText = text, Layout = TextLayout.Detect( text ) };

	public static KeyValues1Document ReadFile( string path )
	{
		var (text, stamp) = FileStamp.Read( path );
		var document = ReadDocument( text );
		document.Stamp = stamp;
		return document;
	}

	public static bool TryParse( string text, out KVObject? root, out KVParseException? error )
	{
		try
		{
			root = Parse( text );
			error = null;
			return true;
		}
		catch ( KVParseException e )
		{
			root = null;
			error = e;
			return false;
		}
	}

	enum TokenKind { End, String, Open, Close, Condition }

	sealed class Parser( string s )
	{
		int pos;
		int depth;

		public KVObject ReadRoot()
		{
			if ( s.Length > 0 && s[0] == TextLayout.ByteOrderMark ) pos = 1;
			var root = NewObject();
			ReadMembers( root, topLevel: true );
			return root;
		}

		static KVObject NewObject() => new( StringComparison.OrdinalIgnoreCase );

		void ReadMembers( KVObject obj, bool topLevel )
		{
			if ( ++depth > MaxDepth ) throw Error( "Nesting is too deep" );
			while ( true )
			{
				var kind = Next( out var key, out int keyStart );
				if ( kind == TokenKind.End )
				{
					if ( !topLevel ) throw Error( "Unterminated block" );
					break;
				}

				if ( kind == TokenKind.Close )
				{
					if ( topLevel ) throw Error( "Unexpected '}'" );
					break;
				}

				if ( kind != TokenKind.String ) { pos = keyStart; throw Error( "Expected a key" ); }

				string? condition = null;
				kind = Next( out var value, out int valueStart );
				if ( kind == TokenKind.Condition )
				{
					condition = value;
					kind = Next( out value, out valueStart );
				}

				KVProperty property;
				if ( kind == TokenKind.Open )
				{
					var child = NewObject();
					ReadMembers( child, topLevel: false );
					property = new KVProperty( key, child );
				}
				else if ( kind == TokenKind.String )
				{
					property = new KVProperty( key, new KVString( value ) );
				}
				else
				{
					pos = valueStart;
					throw Error( $"Expected a value or block after '{key}'" );
				}

				// A conditional may also follow the value.
				int save = pos;
				if ( condition is null && Next( out var after, out _ ) == TokenKind.Condition ) condition = after;
				else pos = save;

				property.Condition = condition;
				obj.Properties.Add( property );
			}
			depth--;
		}

		TokenKind Next( out string text, out int start )
		{
			SkipTrivia();
			start = pos;
			text = "";
			if ( pos >= s.Length ) return TokenKind.End;

			char c = s[pos];
			switch ( c )
			{
				case '{': pos++; return TokenKind.Open;
				case '}': pos++; return TokenKind.Close;
				case '"':
					{
						int end = s.IndexOf( '"', pos + 1 );
						if ( end < 0 ) throw Error( "Unterminated string" );
						text = s.Substring( pos + 1, end - pos - 1 );
						pos = end + 1;
						return TokenKind.String;
					}
				case '[' when pos + 1 < s.Length && s[pos + 1] is '$' or '!':
					{
						int end = s.IndexOf( ']', pos );
						if ( end < 0 ) throw Error( "Unterminated conditional" );
						text = s.Substring( pos + 1, end - pos - 1 );
						pos = end + 1;
						return TokenKind.Condition;
					}
			}

			while ( pos < s.Length && s[pos] is not (' ' or '\t' or '\r' or '\n' or '{' or '}' or '"') )
			{
				if ( s[pos] == '/' && pos + 1 < s.Length && s[pos + 1] == '/' ) break;
				pos++;
			}
			text = s.Substring( start, pos - start );
			return TokenKind.String;
		}

		void SkipTrivia()
		{
			while ( pos < s.Length )
			{
				char c = s[pos];
				if ( c is ' ' or '\t' or '\r' or '\n' or TextLayout.ByteOrderMark ) { pos++; continue; }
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

// The layout the material editor writes.
public static class KeyValues1Writer
{
	// Comments are not kept; neither does the editor keep them.
	public static string Write( KVObject root )
	{
		var sb = new StringBuilder();
		WriteMembers( sb, root, 0 );
		return sb.ToString();
	}

	public static string Write( KeyValues1Document document )
	{
		if ( document.SourceText is { } source && !document.IsModified ) return source;
		return document.Layout.Apply( Write( document.Root ) );
	}

	static void WriteMembers( StringBuilder sb, KVObject obj, int depth )
	{
		foreach ( var p in obj.Properties )
		{
			sb.Append( '\t', depth );
			WriteToken( sb, p.Key, quote: !IsBare( p.Key ) );

			if ( p.Value is KVObject child )
			{
				if ( p.Condition is { } c ) sb.Append( " [" ).Append( c ).Append( ']' );
				sb.Append( '\n' );
				sb.Append( '\t', depth ).Append( "{\n" );
				WriteMembers( sb, child, depth + 1 );
				sb.Append( '\t', depth ).Append( "}\n" );
				continue;
			}

			sb.Append( ' ' );
			WriteToken( sb, p.Value.AsString() ?? "", quote: true );
			if ( p.Condition is { } condition ) sb.Append( " [" ).Append( condition ).Append( ']' );
			sb.Append( '\n' );
		}
	}

	static bool IsBare( string key )
	{
		if ( key.Length == 0 ) return false;
		foreach ( var c in key )
			if ( !char.IsAsciiLetterOrDigit( c ) && c is not ('_' or '.' or '#' or ':' or '-') ) return false;
		return true;
	}

	static void WriteToken( StringBuilder sb, string text, bool quote )
	{
		if ( text.Contains( '"' ) )
			throw new ArgumentException( $"KeyValues1 can't hold a double quote: {text}" );

		if ( quote ) sb.Append( '"' ).Append( text ).Append( '"' );
		else sb.Append( text );
	}
}

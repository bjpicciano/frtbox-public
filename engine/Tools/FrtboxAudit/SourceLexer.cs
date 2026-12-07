namespace Frtbox.Audit;

public enum Ctx : byte { Code, String, Comment, Doc }

public enum Lang { Data, CSharp, Razor, CFamily, Xml, Hash, Bat, Doc }

// "//" right after ":" is not a comment, so URLs stay intact.
public static class SourceLexer
{
	public static Lang LanguageFor( string path, IReadOnlyDictionary<string, List<string>> languages )
	{
		var name = path[( path.LastIndexOf( '/' ) + 1 )..];
		var ext = Path.GetExtension( name ).ToLowerInvariant();
		foreach ( var (lang, exts) in languages )
		{
			if ( exts.Contains( ext ) && Enum.TryParse<Lang>( lang, true, out var l ) )
				return l;
		}
		return Lang.Data;
	}

	public static Ctx[] Classify( string s, Lang lang )
	{
		var ctx = new Ctx[s.Length];
		switch ( lang )
		{
			case Lang.Data: return ctx;
			case Lang.Doc: Array.Fill( ctx, Ctx.Doc ); return ctx;
			case Lang.Xml: ClassifyXml( s, ctx ); return ctx;
			case Lang.Hash: ClassifyHash( s, ctx ); return ctx;
			case Lang.Bat: ClassifyBat( s, ctx ); return ctx;
			default: ClassifyC( s, ctx, lang ); return ctx;
		}
	}

	static void Mark( Ctx[] ctx, int from, int to, Ctx c )
	{
		to = Math.Min( to, ctx.Length );
		for ( int i = from; i < to; i++ ) ctx[i] = c;
	}

	static int EndOfLine( string s, int i )
	{
		int n = s.IndexOf( '\n', i );
		return n < 0 ? s.Length : n;
	}

	static int Until( string s, int from, string end )
	{
		int e = s.IndexOf( end, from, StringComparison.Ordinal );
		return e < 0 ? s.Length : e + end.Length;
	}

	static void ClassifyC( string s, Ctx[] ctx, Lang lang )
	{
		int n = s.Length;
		int i = 0;
		while ( i < n )
		{
			char c = s[i];
			char next = i + 1 < n ? s[i + 1] : '\0';

			if ( c == '/' && next == '/' && ( i == 0 || s[i - 1] != ':' ) )
			{
				int e = EndOfLine( s, i );
				Mark( ctx, i, e, Ctx.Comment );
				i = e;
			}
			else if ( c == '/' && next == '*' )
			{
				int e = Until( s, i + 2, "*/" );
				Mark( ctx, i, e, Ctx.Comment );
				i = e;
			}
			else if ( lang == Lang.Razor && c == '@' && next == '*' )
			{
				int e = Until( s, i + 2, "*@" );
				Mark( ctx, i, e, Ctx.Comment );
				i = e;
			}
			else if ( lang == Lang.Razor && string.CompareOrdinal( s, i, "<!--", 0, 4 ) == 0 )
			{
				int e = Until( s, i + 4, "-->" );
				Mark( ctx, i, e, Ctx.Comment );
				i = e;
			}
			else if ( c == '"' )
			{
				int e = StringEnd( s, i, lang );
				Mark( ctx, i, e, Ctx.String );
				i = e;
			}
			else if ( c == '\'' && lang != Lang.Razor )
			{
				int e = QuoteEnd( s, i, lang == Lang.CSharp ? 12 : int.MaxValue );
				if ( e > 0 ) { Mark( ctx, i, e, Ctx.String ); i = e; }
				else i++;
			}
			else i++;
		}
	}

	static int StringEnd( string s, int i, Lang lang )
	{
		int n = s.Length;
		if ( lang == Lang.CSharp )
		{
			int q = 0;
			while ( i + q < n && s[i + q] == '"' ) q++;
			if ( q >= 3 )
			{
				var fence = new string( '"', q );
				return Until( s, i + q, fence );
			}

			bool verbatim = i > 0 && ( s[i - 1] == '@' || ( s[i - 1] == '$' && i > 1 && s[i - 2] == '@' ) );
			if ( verbatim )
			{
				int j = i + 1;
				while ( j < n )
				{
					if ( s[j] == '"' )
					{
						if ( j + 1 < n && s[j + 1] == '"' ) { j += 2; continue; }
						return j + 1;
					}
					j++;
				}
				return n;
			}
		}

		for ( int j = i + 1; j < n; j++ )
		{
			if ( s[j] == '\\' ) { j++; continue; }
			if ( s[j] == '"' ) return j + 1;
			if ( s[j] == '\n' ) return j;
		}
		return n;
	}

	static int QuoteEnd( string s, int i, int max )
	{
		for ( int j = i + 1; j < s.Length && j - i <= max; j++ )
		{
			if ( s[j] == '\\' ) { j++; continue; }
			if ( s[j] == '\'' ) return j + 1;
			if ( s[j] == '\n' ) return -1;
		}
		return -1;
	}

	static void ClassifyXml( string s, Ctx[] ctx )
	{
		int i = 0;
		while ( ( i = s.IndexOf( "<!--", i, StringComparison.Ordinal ) ) >= 0 )
		{
			int e = Until( s, i + 4, "-->" );
			Mark( ctx, i, e, Ctx.Comment );
			i = e;
		}
	}

	static void ClassifyHash( string s, Ctx[] ctx )
	{
		for ( int i = 0; i < s.Length; i++ )
		{
			if ( s[i] == '#' && ( i == 0 || char.IsWhiteSpace( s[i - 1] ) ) )
			{
				int e = EndOfLine( s, i );
				Mark( ctx, i, e, Ctx.Comment );
				i = e;
			}
		}
	}

	static void ClassifyBat( string s, Ctx[] ctx )
	{
		int start = 0;
		while ( start < s.Length )
		{
			int e = EndOfLine( s, start );
			var line = s.AsSpan( start, e - start ).TrimStart();
			if ( line.StartsWith( "::" ) || line.StartsWith( "rem ", StringComparison.OrdinalIgnoreCase ) || line.Equals( "rem", StringComparison.OrdinalIgnoreCase ) )
				Mark( ctx, start, e, Ctx.Comment );
			start = e + 1;
		}
	}
}

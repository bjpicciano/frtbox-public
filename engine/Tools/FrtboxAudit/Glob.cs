using System.Text;
using System.Text.RegularExpressions;

namespace Frtbox.Audit;

public sealed class Glob
{
	readonly Regex regex;
	readonly bool nameOnly;
	public string Pattern { get; }

	public Glob( string pattern )
	{
		Pattern = pattern;
		var p = pattern.Replace( '\\', '/' );
		nameOnly = !p.Contains( '/' );
		regex = new Regex( ToRegex( pattern ), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant );
	}

	public bool IsMatch( string path ) => nameOnly ? regex.IsMatch( path.AsSpan( path.LastIndexOf( '/' ) + 1 ) ) : regex.IsMatch( path );

	public static bool IsSpecific( string pattern, int minDepth = 3 )
	{
		var p = pattern.Replace( '\\', '/' );
		if ( !p.Contains( '/' ) ) return false;
		var parts = p.Trim( '/' ).Split( '/' );
		static bool Wild( string part ) => part.Length == 0 || part.IndexOfAny( ['*', '?', '{', '}', ','] ) >= 0;
		if ( parts[..^1].Any( Wild ) ) return false;
		return !Wild( parts[^1] ) || parts.Length - 1 >= minDepth;
	}

	internal static string ToRegex( string pattern )
	{
		var p = pattern.Replace( '\\', '/' ).TrimStart( '/' );
		if ( p.Length == 0 ) throw new ArgumentException( $"empty glob '{pattern}'" );
		var sb = new StringBuilder( "^" );
		int depth = 0;
		for ( int i = 0; i < p.Length; i++ )
		{
			char c = p[i];
			switch ( c )
			{
				case '*' when i + 1 < p.Length && p[i + 1] == '*':
					i++;
					if ( i + 1 < p.Length && p[i + 1] == '/' ) { i++; sb.Append( "(?:.*/)?" ); }
					else sb.Append( ".*" );
					break;
				case '*': sb.Append( "[^/]*" ); break;
				case '?': sb.Append( "[^/]" ); break;
				case '{': depth++; sb.Append( "(?:" ); break;
				case '}' when depth > 0: depth--; sb.Append( ')' ); break;
				case '}': throw new ArgumentException( $"unbalanced '}}' in glob '{pattern}'" );
				case ',' when depth > 0: sb.Append( '|' ); break;
				default: sb.Append( Regex.Escape( c.ToString() ) ); break;
			}
		}
		if ( depth != 0 ) throw new ArgumentException( $"unbalanced '{{' in glob '{pattern}'" );
		sb.Append( '$' );
		return sb.ToString();
	}
}

public sealed class GlobSet
{
	readonly Glob[] globs;

	public GlobSet( IEnumerable<string> patterns ) => globs = patterns.Select( p => new Glob( p ) ).ToArray();

	public bool IsEmpty => globs.Length == 0;

	public bool IsMatch( string path )
	{
		foreach ( var g in globs )
			if ( g.IsMatch( path ) ) return true;
		return false;
	}

	public Glob? FirstMatch( string path ) => globs.FirstOrDefault( g => g.IsMatch( path ) );
}

public static class LicenseExpression
{
	public static bool IsOpen( string? expression, IReadOnlyCollection<string> open )
	{
		if ( string.IsNullOrWhiteSpace( expression ) ) return false;
		var set = new HashSet<string>( open, StringComparer.OrdinalIgnoreCase );
		var e = expression.Replace( "(", " " ).Replace( ")", " " ).Trim();
		if ( set.Contains( e ) ) return true;

		// Every AND term must be open; an OR term is open when any alternative is. A WITH exception from the SPDX list only adds
		// permissions, but a custom one (LicenseRef-, DocumentRef-, AdditionRef-) can say anything, so it is not open.
		foreach ( var andTerm in Regex.Split( e, @"\s+AND\s+", RegexOptions.IgnoreCase ) )
		{
			var anyOpen = Regex.Split( andTerm, @"\s+OR\s+", RegexOptions.IgnoreCase ).Any( alt =>
			{
				var parts = Regex.Split( alt, @"\s+WITH\s+", RegexOptions.IgnoreCase );
				return set.Contains( parts[0].Trim() ) && parts.Skip( 1 ).All( x => !Regex.IsMatch( x, @"(?:License|Document|Addition)Ref-", RegexOptions.IgnoreCase ) );
			} );
			if ( !anyOpen ) return false;
		}
		return true;
	}
}

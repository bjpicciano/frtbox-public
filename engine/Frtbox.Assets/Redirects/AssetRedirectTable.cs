using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Frtbox.Assets.Paths;

namespace Frtbox.Assets.Redirects;

public enum AssetRedirectKind
{
	Path,
	Prefix,
	Glob,
}

public sealed record AssetRedirect( AssetRedirectKind Kind, string Pattern, string To, string Why, int Index )
{
	internal Regex? GlobRegex { get; init; }

	// A redirect never changes a resource's type.
	public string Extension => AssetPath.Extension( To );

	public bool Matches( string key )
	{
		if ( AssetPath.Extension( key ) != Extension ) return false;
		return Kind switch
		{
			AssetRedirectKind.Path => key == Pattern,
			AssetRedirectKind.Prefix => key.StartsWith( Pattern, StringComparison.Ordinal ),
			_ => GlobRegex!.IsMatch( key ),
		};
	}
}

public sealed record AssetRedirectResolution( string RequestedPath, string SourcePath, AssetRedirect Redirect );

public sealed class AssetRedirectException( string message ) : Exception( message );

// Placeholders for well-known asset paths that existing projects reference but nobody can ship any more (the citizen model, its clothing, old content props).
// The resource keeps the requested path as its name and saves it back: engine code classifies models by that path (the dresser, the avatar catalogue).
// JSON GameResources are not redirected: a missing one resolves to null through ResourceLibrary.Get, while a stub would show in path-based listings.
// The audit tool, standalone by design, reads the same file.
public sealed class AssetRedirectTable
{
	public const string CoreFile = "asset_redirects.json";

	public static IReadOnlySet<string> RedirectableExtensions { get; } = new HashSet<string>( StringComparer.Ordinal ) { "vmdl", "vmat", "vtex" };

	public static AssetRedirectTable Empty { get; } = new( [] );

	readonly Dictionary<string, AssetRedirect> exact = new( StringComparer.Ordinal );
	readonly List<AssetRedirect> prefixes;
	readonly List<AssetRedirect> globs;

	public IReadOnlyList<AssetRedirect> Redirects { get; }

	AssetRedirectTable( List<AssetRedirect> redirects )
	{
		Redirects = redirects;
		foreach ( var r in redirects.Where( r => r.Kind == AssetRedirectKind.Path ) ) exact[r.Pattern] = r;
		prefixes = redirects.Where( r => r.Kind == AssetRedirectKind.Prefix ).OrderByDescending( r => r.Pattern.Length ).ToList();
		globs = redirects.Where( r => r.Kind == AssetRedirectKind.Glob ).ToList();
	}

	public AssetRedirect? Match( string path )
	{
		var key = AssetPath.Key( path );
		if ( exact.TryGetValue( key, out var hit ) ) return hit;
		return prefixes.FirstOrDefault( r => r.Matches( key ) ) ?? globs.FirstOrDefault( r => r.Matches( key ) );
	}

	public AssetRedirectResolution? Resolve( string requestedPath, AssetRoots roots ) => Resolve( requestedPath, p => roots.Resolve( p ).Found );

	public AssetRedirectResolution? Resolve( string requestedPath, Func<string, bool> resolvesToRealFile )
	{
		var rule = Match( requestedPath );
		if ( rule is null || resolvesToRealFile( requestedPath ) ) return null;
		return new AssetRedirectResolution( AssetPath.Normalize( requestedPath ), rule.To, rule );
	}

	public static AssetRedirectTable Load( string file ) => Parse( File.ReadAllText( file ) );

	public static AssetRedirectTable Parse( string json )
	{
		JsonDocument doc;
		try
		{
			doc = JsonDocument.Parse( json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } );
		}
		catch ( JsonException e )
		{
			throw new AssetRedirectException( $"not valid JSON: {e.Message}" );
		}

		using ( doc )
		{
			if ( doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty( "Redirects", out var array ) || array.ValueKind != JsonValueKind.Array )
				throw new AssetRedirectException( "expected an object with a \"Redirects\" array" );

			var list = new List<AssetRedirect>();
			var seen = new HashSet<(AssetRedirectKind, string)>();
			foreach ( var entry in array.EnumerateArray() )
			{
				var r = ReadEntry( entry, list.Count );
				if ( !seen.Add( (r.Kind, r.Pattern) ) ) throw Error( r.Index, $"{r.Kind} '{r.Pattern}' is listed twice" );
				list.Add( r );
			}

			var table = new AssetRedirectTable( list );
			foreach ( var r in list )
			{
				var chained = table.Match( r.To );
				if ( chained is not null ) throw Error( r.Index, $"its target '{r.To}' is itself redirected by entry {chained.Index}" );
			}
			return table;
		}
	}

	static AssetRedirect ReadEntry( JsonElement e, int index )
	{
		if ( e.ValueKind != JsonValueKind.Object ) throw Error( index, "is not an object" );
		string? Get( string name ) => e.TryGetProperty( name, out var v ) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

		var kinds = new[] { AssetRedirectKind.Path, AssetRedirectKind.Prefix, AssetRedirectKind.Glob }.Where( k => Get( k.ToString() ) is not null ).ToList();
		if ( kinds.Count != 1 ) throw Error( index, "needs exactly one of Path, Prefix or Glob" );
		var kind = kinds[0];
		var raw = Get( kind.ToString() )!;

		var to = Get( "To" );
		if ( string.IsNullOrWhiteSpace( to ) ) throw Error( index, "needs a To" );
		to = AssetPath.Normalize( to );
		var extension = AssetPath.Extension( to );
		if ( extension.Length == 0 ) throw Error( index, $"To '{to}' has no extension" );
		if ( !RedirectableExtensions.Contains( extension ) )
			throw Error( index, $"To '{to}' is a .{extension}; only {string.Join( ", ", RedirectableExtensions.Select( x => "." + x ) )} resources are redirected" );
		if ( string.IsNullOrWhiteSpace( Get( "Why" ) ) ) throw Error( index, "needs a Why" );

		var pattern = kind == AssetRedirectKind.Prefix
			? AssetPath.Key( raw ).TrimEnd( '/' ) + "/"
			: AssetPath.Key( raw );
		if ( pattern.Length == 0 || pattern == "/" ) throw Error( index, $"{kind} is empty" );

		Regex? regex = null;
		switch ( kind )
		{
			case AssetRedirectKind.Path:
				if ( AssetPath.Extension( pattern ) != extension )
					throw Error( index, $"Path '{pattern}' and To '{to}' have different extensions" );
				break;
			case AssetRedirectKind.Prefix:
				if ( !raw.TrimEnd().EndsWith( '/' ) ) throw Error( index, $"Prefix '{raw}' must end with /" );
				if ( pattern.IndexOfAny( ['*', '?'] ) >= 0 ) throw Error( index, $"Prefix '{raw}' has a wildcard; use Glob" );
				break;
			case AssetRedirectKind.Glob:
				if ( pattern.IndexOfAny( ['*', '?'] ) < 0 ) throw Error( index, $"Glob '{raw}' has no wildcard; use Path or Prefix" );
				if ( LiteralExtension( pattern ) is { } literal && literal != extension )
					throw Error( index, $"Glob '{raw}' only matches .{literal} files, which To '{to}' cannot serve" );
				regex = GlobToRegex( pattern );
				break;
		}

		return new AssetRedirect( kind, pattern, to, Get( "Why" )!, index ) { GlobRegex = regex };
	}

	static string? LiteralExtension( string glob )
	{
		var name = glob[(glob.LastIndexOf( '/' ) + 1)..];
		int dot = name.LastIndexOf( '.' );
		if ( dot < 0 || dot == name.Length - 1 ) return null;
		var ext = name[(dot + 1)..];
		return ext.IndexOfAny( ['*', '?'] ) >= 0 ? null : ext;
	}

	internal static Regex GlobToRegex( string glob )
	{
		var sb = new StringBuilder( "^" );
		for ( int i = 0; i < glob.Length; i++ )
		{
			char c = glob[i];
			if ( c == '*' && i + 1 < glob.Length && glob[i + 1] == '*' )
			{
				i++;
				if ( i + 1 < glob.Length && glob[i + 1] == '/' ) { i++; sb.Append( "(?:.*/)?" ); }
				else sb.Append( ".*" );
			}
			else if ( c == '*' ) sb.Append( "[^/]*" );
			else if ( c == '?' ) sb.Append( "[^/]" );
			else sb.Append( Regex.Escape( c.ToString() ) );
		}
		return new Regex( sb.Append( '$' ).ToString(), RegexOptions.CultureInvariant );
	}

	static AssetRedirectException Error( int index, string message ) => new( $"redirect entry {index} {message}" );
}

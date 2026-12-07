using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Frtbox.Audit;

public sealed class DependencyIndex
{
	public sealed record Component( string Name, string? License, string? LicenseFile, int Line, IReadOnlyList<string> Ships );

	public IReadOnlyList<Component> Components { get; }

	DependencyIndex( List<Component> components ) => Components = components;

	public Component? Find( string name ) => Components.FirstOrDefault( c => string.Equals( c.Name, name, StringComparison.OrdinalIgnoreCase ) );

	public static string LicenseSlug( Component c ) => c.LicenseFile ?? c.Name.ToLowerInvariant().Replace( ' ', '-' );

	public static DependencyIndex Parse( string json )
	{
		using var doc = JsonDocument.Parse( json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true } );
		var list = new List<Component>();
		if ( doc.RootElement.TryGetProperty( "Components", out var comps ) && comps.ValueKind == JsonValueKind.Array )
		{
			var lines = new LineFinder( json );
			foreach ( var c in comps.EnumerateArray() )
			{
				var name = Str( c, "Name" ) ?? "";
				var ships = c.TryGetProperty( "Ships", out var s ) && s.ValueKind == JsonValueKind.Array ? s.EnumerateArray().Select( x => x.GetString() ?? "" ).Where( x => x.Length > 0 ).ToList() : [];
				list.Add( new Component( name, Str( c, "License" ), Str( c, "LicenseFile" ), lines.Find( "\"Name\"", name ), ships ) );
			}
		}
		return new DependencyIndex( list );
	}

	internal static string? Str( JsonElement e, string name ) =>
		e.TryGetProperty( name, out var v ) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public sealed class ProvenanceManifest
{
	public sealed record Entry( string? Path, string? Origin, string? Author, string? License, int Line )
	{
		public bool IsComplete => !string.IsNullOrWhiteSpace( Path ) && !string.IsNullOrWhiteSpace( Origin ) && !string.IsNullOrWhiteSpace( Author ) && !string.IsNullOrWhiteSpace( License );
	}

	public IReadOnlyList<Entry> Entries { get; }

	ProvenanceManifest( List<Entry> entries ) => Entries = entries;

	public static readonly ProvenanceManifest Empty = new( [] );

	public static ProvenanceManifest Parse( string json )
	{
		using var doc = JsonDocument.Parse( json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true } );
		var list = new List<Entry>();
		if ( doc.RootElement.TryGetProperty( "Assets", out var assets ) && assets.ValueKind == JsonValueKind.Array )
		{
			var lines = new LineFinder( json );
			foreach ( var a in assets.EnumerateArray() )
			{
				var path = DependencyIndex.Str( a, "Path" );
				list.Add( new Entry( path, DependencyIndex.Str( a, "Origin" ), DependencyIndex.Str( a, "Author" ), DependencyIndex.Str( a, "License" ), path is null ? 0 : lines.Find( "\"Path\"", path ) ) );
			}
		}
		return new ProvenanceManifest( list );
	}
}

sealed class LineFinder( string json )
{
	int cursor;

	public int Find( string key, string value )
	{
		var needle = "\"" + value + "\"";
		int i = cursor;
		while ( ( i = json.IndexOf( key, i, StringComparison.Ordinal ) ) >= 0 )
		{
			int colon = json.IndexOf( ':', i + key.Length );
			if ( colon < 0 ) break;
			int v = colon + 1;
			while ( v < json.Length && char.IsWhiteSpace( json[v] ) ) v++;
			if ( string.CompareOrdinal( json, v, needle, 0, needle.Length ) == 0 )
			{
				cursor = v;
				return 1 + json.AsSpan( 0, v ).Count( '\n' );
			}
			i = colon;
		}
		return 0;
	}
}

// Matches as the engine reader does (engine/Frtbox.Assets/Redirects/AssetRedirectTable.cs), which owns the format.
public sealed class AssetRedirects
{
	public enum Kind { Path, Prefix, Glob }

	public sealed record Rule( Kind Kind, string Pattern, string Extension )
	{
		internal Regex? GlobRegex { get; init; }
	}

	public IReadOnlyList<Rule> Rules { get; }

	AssetRedirects( List<Rule> rules ) => Rules = rules;

	public static readonly AssetRedirects Empty = new( [] );

	// As AssetRedirectTable.RedirectableExtensions enforces.
	public static readonly IReadOnlySet<string> RedirectableExtensions = new HashSet<string>( StringComparer.Ordinal ) { "vmdl", "vmat", "vtex" };

	public static AssetRedirects Parse( string json )
	{
		using var doc = JsonDocument.Parse( json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true } );
		if ( doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty( "Redirects", out var array ) || array.ValueKind != JsonValueKind.Array )
			throw new InvalidDataException( "expected an object with a \"Redirects\" array" );

		var list = new List<Rule>();
		foreach ( var e in array.EnumerateArray() )
		{
			int index = list.Count;
			if ( e.ValueKind != JsonValueKind.Object ) throw new InvalidDataException( $"redirect entry {index} is not an object" );
			var kinds = Enum.GetValues<Kind>().Where( k => DependencyIndex.Str( e, k.ToString() ) is not null ).ToList();
			if ( kinds.Count != 1 ) throw new InvalidDataException( $"redirect entry {index} needs exactly one of Path, Prefix or Glob" );
			var extension = Extension( Key( DependencyIndex.Str( e, "To" ) ?? "" ) );
			if ( extension.Length == 0 ) throw new InvalidDataException( $"redirect entry {index} needs a To with an extension" );
			if ( !RedirectableExtensions.Contains( extension ) )
				throw new InvalidDataException( $"redirect entry {index} has a To of type .{extension}; only {string.Join( ", ", RedirectableExtensions.Order().Select( x => "." + x ) )} resources are redirected" );

			var raw = Key( DependencyIndex.Str( e, kinds[0].ToString() )! );
			if ( raw.Length == 0 ) throw new InvalidDataException( $"redirect entry {index} has an empty {kinds[0]}" );
			list.Add( kinds[0] switch
			{
				Kind.Prefix => new Rule( Kind.Prefix, raw.TrimEnd( '/' ) + "/", extension ),
				Kind.Glob => new Rule( Kind.Glob, raw, extension ) { GlobRegex = GlobRegex( raw ) },
				_ => new Rule( Kind.Path, raw, extension ),
			} );
		}
		return new AssetRedirects( list );
	}

	public bool Covers( string reference, string? folderExtension = null )
	{
		var key = Key( reference );
		var extension = Extension( key );
		if ( extension.Length > 0 )
			return Rules.Any( r => r.Extension == extension && r.Kind switch
			{
				Kind.Path => key == r.Pattern,
				Kind.Prefix => key.StartsWith( r.Pattern, StringComparison.Ordinal ),
				_ => r.GlobRegex!.IsMatch( key ),
			} );

		var folder = key.TrimEnd( '/' ).Split( '/' );
		var wanted = folderExtension is null ? null : Extension( Key( "x." + folderExtension ) );
		return folder.Length > 0 && folder[0].Length > 0 && Rules.Any( r => ( wanted is null || r.Extension == wanted ) && ServesInside( r, folder ) );
	}

	static bool ServesInside( Rule r, string[] folder )
	{
		var segments = r.Pattern.TrimEnd( '/' ).Split( '/' );
		string[] dir = r.Kind == Kind.Prefix ? [.. segments, "**"] : segments[..^1];
		for ( int i = 0; i < folder.Length; i++ )
		{
			if ( i >= dir.Length ) return false;
			if ( dir[i] == "**" ) return true;
			if ( !Regex.IsMatch( folder[i], "^" + SegmentRegex( dir[i] ) + "$", RegexOptions.CultureInvariant ) ) return false;
		}
		return true;
	}

	internal static string Key( string path )
	{
		path = path.Trim().Replace( '\\', '/' );
		var parts = new List<string>();
		foreach ( var part in path.Split( '/', StringSplitOptions.RemoveEmptyEntries ) )
		{
			if ( part == "." ) continue;
			if ( part == ".." && parts.Count > 0 && parts[^1] != ".." ) parts.RemoveAt( parts.Count - 1 );
			else parts.Add( part );
		}
		var key = string.Join( '/', parts ).ToLowerInvariant();
		if ( path.EndsWith( '/' ) && key.Length > 0 ) key += "/";
		int dot = key.LastIndexOf( '.' ), slash = key.LastIndexOf( '/' );
		if ( key.EndsWith( "_c", StringComparison.Ordinal ) && dot > slash && dot < key.Length - 3 ) key = key[..^2];
		return key;
	}

	static string Extension( string key )
	{
		int dot = key.LastIndexOf( '.' ), slash = key.LastIndexOf( '/' );
		return dot > slash && dot < key.Length - 1 ? key[( dot + 1 )..] : "";
	}

	static Regex GlobRegex( string glob )
	{
		var sb = new StringBuilder( "^" );
		for ( int i = 0; i < glob.Length; i++ )
		{
			if ( glob[i] == '*' && i + 1 < glob.Length && glob[i + 1] == '*' )
			{
				i++;
				if ( i + 1 < glob.Length && glob[i + 1] == '/' ) { i++; sb.Append( "(?:.*/)?" ); }
				else sb.Append( ".*" );
			}
			else sb.Append( SegmentRegex( glob[i].ToString() ) );
		}
		return new Regex( sb.Append( '$' ).ToString(), RegexOptions.CultureInvariant );
	}

	static string SegmentRegex( string segment ) => string.Concat( segment.Select( c => c switch { '*' => "[^/]*", '?' => "[^/]", _ => Regex.Escape( c.ToString() ) } ) );
}

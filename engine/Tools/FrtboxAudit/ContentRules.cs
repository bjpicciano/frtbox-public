using System.Text.RegularExpressions;

namespace Frtbox.Audit;

public sealed class TextFile
{
	public string Path { get; }
	public string Text { get; }
	public Lang Lang { get; }
	readonly int[] lineStarts;
	Ctx[]? ctx;

	public TextFile( string path, string text, Lang lang )
	{
		Path = path;
		Text = text;
		Lang = lang;
		var starts = new List<int> { 0 };
		for ( int i = 0; i < text.Length; i++ )
			if ( text[i] == '\n' ) starts.Add( i + 1 );
		lineStarts = starts.ToArray();
	}

	public Ctx[] Contexts => ctx ??= SourceLexer.Classify( Text, Lang );

	public int LineCount => lineStarts.Length;

	public int LineOf( int offset )
	{
		int i = Array.BinarySearch( lineStarts, offset );
		return ( i >= 0 ? i : ~i - 1 ) + 1;
	}

	public string Line( int line )
	{
		int start = lineStarts[line - 1];
		int end = line < lineStarts.Length ? lineStarts[line] : Text.Length;
		return Text[start..end].TrimEnd( '\r', '\n' );
	}

	public int OffsetOfLine( int line ) => lineStarts[Math.Clamp( line, 1, lineStarts.Length ) - 1];
}

sealed class CompiledScope( Scope scope )
{
	public readonly GlobSet Include = new( scope.Include );
	public readonly GlobSet Exclude = new( scope.Exclude );
	public readonly HashSet<Ctx> Contexts = [.. scope.Contexts];

	public readonly Regex? SkipKeys = scope.SkipKeys.Count == 0 ? null : new Regex(
		$@"""(?:{string.Join( "|", scope.SkipKeys.Select( Regex.Escape ) )})""\s*:\s*(?:""(?:[^""\\\n]|\\.)*""|\[(?:\s*""(?:[^""\\\n]|\\.)*""\s*,?)*\s*\])",
		RegexOptions.CultureInvariant );

	public bool Applies( string path ) => ( Include.IsEmpty || Include.IsMatch( path ) ) && !Exclude.IsMatch( path );
}

abstract class TextRule
{
	public RuleDef Def { get; }
	readonly CompiledScope[] scopes;
	readonly GlobSet exclude;

	protected TextRule( RuleDef def )
	{
		Def = def;
		scopes = ( def.Scopes.Count > 0 ? def.Scopes : [new Scope()] ).Select( s => new CompiledScope( s ) ).ToArray();
		exclude = new GlobSet( def.Exclude );
	}

	public CompiledScope? ScopeFor( string path )
	{
		if ( exclude.IsMatch( path ) ) return null;
		return scopes.FirstOrDefault( s => s.Applies( path ) );
	}

	public abstract void Check( TextFile file, CompiledScope scope, List<Finding> output );

	protected static Regex Compile( string pattern, bool ignoreCase ) =>
		new( pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline | ( ignoreCase ? RegexOptions.IgnoreCase : 0 ) );

	protected static string Evidence( string line, string? secret = null )
	{
		var e = line.Trim();
		if ( secret is not null ) e = e.Replace( secret, Redacted( secret ) );
		return e.Length > 200 ? e[..197] + "..." : e;
	}

	internal static string Redacted( string secret ) => secret.Length <= 12 ? "[redacted]" : secret[..12] + "...[redacted]";

	// copyright-review runs last: it reads what the other rules found in the same file.
	public int Order => Def.Kind == "copyright-review" ? 1 : 0;

	public static TextRule Create( RuleDef def, RuleSet set, AssetIndex assets, AssetRedirects redirects ) => def.Kind switch
	{
		"content" => new RegexRule( def ),
		"copyright-review" => new CopyrightReviewRule( def, set ),
		"nuget" => new NugetRule( def ),
		"art-reference" => new ArtReferenceRule( def, assets, redirects ),
		"descriptor-sources" => new DescriptorSourcesRule( def, assets ),
		_ => throw new ArgumentException( def.Kind ),
	};
}

class RegexRule : TextRule
{
	readonly Regex[] regexes;

	public RegexRule( RuleDef def, params string[] extra ) : base( def ) =>
		regexes = def.Regex.Concat( extra ).Select( r => Compile( r, def.IgnoreCase ) ).ToArray();

	protected virtual string? Accept( Match m, TextFile file ) => m.Value;

	public override void Check( TextFile file, CompiledScope scope, List<Finding> output )
	{
		var perLine = new SortedDictionary<int, (Match Match, string Value)>();
		var skipped = scope.SkipKeys?.Matches( file.Text ).Select( x => (x.Index, End: x.Index + x.Length) ).ToList() ?? [];
		foreach ( var regex in regexes )
		{
			foreach ( Match m in regex.Matches( file.Text ) )
			{
				if ( m.Length == 0 || !scope.Contexts.Contains( file.Contexts[m.Index] ) ) continue;
				if ( skipped.Any( s => m.Index >= s.Index && m.Index < s.End ) ) continue;
				int line = file.LineOf( m.Index );
				if ( perLine.TryGetValue( line, out var existing ) && existing.Match.Index <= m.Index ) continue;
				if ( Accept( m, file ) is { } value ) perLine[line] = (m, value);
			}
		}
		if ( perLine.Count == 0 ) return;

		var hits = Def.PerFile ? perLine.Take( 1 ) : perLine;
		foreach ( var (line, (m, raw)) in hits )
		{
			var value = Def.Redact ? Redacted( raw ) : raw;
			var message = ( Def.Message ?? "{match}" ).Replace( "{match}", value );
			if ( Def.PerFile && perLine.Count > 1 ) message += $" (+{perLine.Count - 1} more lines in this file)";
			output.Add( new Finding( Def.Id, Def.Severity, file.Path, line, message, Evidence( file.Line( line ), Def.Redact ? m.Value : null ) ) );
		}
	}
}

// A reference the engine redirects to a placeholder of ours is satisfied: existing projects keep their paths and load our stand-ins.
sealed class ArtReferenceRule : RegexRule
{
	readonly Regex only;
	readonly HashSet<string> artRoots;
	readonly AssetIndex assets;
	readonly AssetRedirects redirects;

	public ArtReferenceRule( RuleDef def, AssetIndex assets, AssetRedirects redirects ) : base( def, Token( def.Prefixes.Concat( def.SharedPrefixes ) ) )
	{
		this.assets = assets;
		this.redirects = redirects;
		artRoots = new HashSet<string>( def.ArtRoots, StringComparer.OrdinalIgnoreCase );
		only = new Regex( "^(?:" + Alternation( def.Prefixes ) + ")(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant );
	}

	internal static string Alternation( IEnumerable<string> prefixes ) =>
		OrNever( string.Join( "|", prefixes.Select( p => Regex.Escape( p ).Replace( @"\*", "[a-z0-9_\\-]*" ) ) ) );

	internal static string OrNever( string alternation ) => alternation.Length == 0 ? "(?!)" : alternation;

	static string Token( IEnumerable<string> prefixes ) => $@"(?<![\w./\\-])(?:{Alternation( prefixes )})(?![\w.\-])[^\s""'<>(){{}}\[\],;|*]*";

	protected override string? Accept( Match m, TextFile file )
	{
		var token = m.Value.TrimEnd( '.', '\\' );
		if ( redirects.Covers( token, BuiltExtension( m, file ) ) ) return null;
		if ( only.IsMatch( token ) ) return token;

		// A compiled name (x.vsnd) stands for its source (x.wav, ...), so look both up.
		var ext = Path.GetExtension( token );
		string[] candidates = Def.Aliases.FirstOrDefault( a => a.Key.Equals( ext, StringComparison.OrdinalIgnoreCase ) ).Value is { } sources
			? [token, .. sources.Select( s => token[..^ext.Length] + s )]
			: [token];
		if ( candidates.Any( c => assets.Resolves( c, root => !artRoots.Contains( root ) ) ) ) return null;
		if ( candidates.Any( c => assets.Resolves( c, artRoots.Contains ) ) ) return token;

		// Resolves nowhere: an asset reference left dangling (by deleting Facepunch art, say) counts; an untracked source image,
		// mesh or sound, or a compiled name for one, is a different problem, reported by art.untracked-source.
		bool source = Def.SourceExtensions.Contains( ext, StringComparer.OrdinalIgnoreCase ) || candidates.Length > 1;
		return source ? null : token;
	}

	static readonly Regex TrailingExtension = new( @"\.([A-Za-z0-9_]+?)(?:_c)?$", RegexOptions.CultureInvariant );

	static readonly Regex JoinedLiteral = new( @"^\s*\+(?:[^;""\n]*\+)?\s*\$?@?""(?<lit>[^""\n]*)""", RegexOptions.CultureInvariant );

	static string? BuiltExtension( Match m, TextFile file )
	{
		int end = m.Index + m.Length;
		if ( end >= file.Text.Length || file.Contexts[m.Index] != Ctx.String ) return null;
		int i = end;
		while ( i < file.Text.Length && file.Text[i] != '\n' && file.Contexts[i] == Ctx.String ) i++;
		var tail = file.Text[end..i].TrimEnd( '"', '\'', '\r' );
		if ( tail.Length == 0 )
		{
			int eol = file.Text.IndexOf( '\n', i );
			var rest = file.Text[i..( eol < 0 ? file.Text.Length : eol )];
			if ( JoinedLiteral.Match( rest ) is not { Success: true } joined ) return null;
			tail = joined.Groups["lit"].Value;
		}
		var e = TrailingExtension.Match( tail );
		return e.Success ? e.Groups[1].Value : null;
	}

	public static IEnumerable<string> UncoveredFolders( RuleDef def, AssetIndex assets )
	{
		// "." lets a file prefix cover its sidecars (x.vmdl covers x.vmdl.meta).
		var all = new Regex( "^(?:" + Alternation( def.Prefixes.Concat( def.SharedPrefixes ) ) + ")(?:[/.]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant );
		var roots = new HashSet<string>( def.ArtRoots, StringComparer.OrdinalIgnoreCase );
		return assets.Assets
			.Where( a => roots.Contains( a.Root ) && a.Rel.Contains( '/' ) && !all.IsMatch( a.Rel ) )
			.Select( a => string.Join( '/', a.Rel.Split( '/' ).Take( 2 ) ) )
			.Distinct( StringComparer.OrdinalIgnoreCase )
			.Order( StringComparer.Ordinal );
	}
}

sealed class DescriptorSourcesRule : RegexRule
{
	readonly AssetIndex assets;
	readonly Dictionary<string, List<string>> aliases;

	public DescriptorSourcesRule( RuleDef def, AssetIndex assets ) : base( def, Reference( def ) )
	{
		this.assets = assets;
		aliases = new Dictionary<string, List<string>>( def.Aliases, StringComparer.OrdinalIgnoreCase );
	}

	static string Reference( RuleDef def )
	{
		var exts = def.SourceExtensions.Concat( def.Aliases.Keys ).Select( e => Regex.Escape( e.TrimStart( '.' ) ) );
		return $@"(?<=[""'])[^""'\r\n]+?\.(?:{ArtReferenceRule.OrNever( string.Join( "|", exts ) )})(?=[""'])";
	}

	protected override string? Accept( Match m, TextFile file )
	{
		var reference = m.Value.Replace( '\\', '/' ).TrimStart( '/' );
		var ext = Path.GetExtension( reference );
		var candidates = aliases.TryGetValue( ext, out var sources )
			? sources.Select( s => reference[..^ext.Length] + s )
			: [reference];
		var dir = file.Path[..( file.Path.LastIndexOf( '/' ) + 1 )];
		foreach ( var c in candidates )
			if ( assets.Resolves( c ) || assets.ExistsFull( dir + c ) ) return null;
		return reference;
	}
}

// game/core/ mounts as an asset root.
public sealed class AssetIndex
{
	readonly Dictionary<string, HashSet<string>> rootsByRel = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> full = new( StringComparer.OrdinalIgnoreCase );
	readonly List<(string Root, string Rel)> assets = [];

	public AssetIndex( IEnumerable<string> paths )
	{
		foreach ( var p in paths )
		{
			full.Add( p );
			if ( Split( p ) is not { } a ) continue;
			assets.Add( a );
			// The file and each folder above it, so a reference to a folder resolves too.
			for ( var rel = a.Rel; rel.Length > 0; rel = rel.Contains( '/' ) ? rel[..rel.LastIndexOf( '/' )] : "" )
			{
				if ( !rootsByRel.TryGetValue( rel, out var roots ) ) rootsByRel[rel] = roots = new( StringComparer.OrdinalIgnoreCase );
				roots.Add( a.Root );
			}
		}
	}

	public IReadOnlyList<(string Root, string Rel)> Assets => assets;

	public static (string Root, string Rel)? Split( string path )
	{
		int i = path.IndexOf( "/Assets/", StringComparison.OrdinalIgnoreCase );
		if ( i >= 0 ) return (path[..( i + 7 )], path[( i + 8 )..]);
		if ( path.StartsWith( "game/core/", StringComparison.OrdinalIgnoreCase ) ) return ("game/core", path[10..]);
		return null;
	}

	public bool Resolves( string rel, Func<string, bool>? root = null )
	{
		rel = rel.Trim().TrimEnd( '/' );
		if ( rel.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) rel = rel[..^2];
		return rootsByRel.TryGetValue( rel, out var roots ) && ( root is null || roots.Any( root ) );
	}

	public bool ExistsFull( string path ) => full.Contains( path );
}

sealed class NugetRule : TextRule
{
	static readonly Regex Tag = new( @"<Package(?:Reference|Version)\b[^>]*?\b(?:Include|Update)\s*=\s*""(?<id>[^""]+)""[^>]*>", RegexOptions.Compiled | RegexOptions.IgnoreCase );
	static readonly Regex VersionAttr = new( @"\bVersion\s*=\s*""(?<v>[^""]*)""", RegexOptions.Compiled | RegexOptions.IgnoreCase );
	readonly (Glob Glob, PackageVerdict Verdict)[] packages;

	public NugetRule( RuleDef def ) : base( def ) => packages = def.Packages.Select( p => (new Glob( p.Id ), p) ).ToArray();

	public override void Check( TextFile file, CompiledScope scope, List<Finding> output )
	{
		foreach ( Match m in Tag.Matches( file.Text ) )
		{
			if ( file.Contexts[m.Index] != Ctx.Code ) continue;
			var id = m.Groups["id"].Value;
			var verdict = packages.FirstOrDefault( p => p.Glob.IsMatch( id ) ).Verdict;
			if ( verdict is null ) continue;

			var versionValue = VersionAttr.Match( m.Value ) is { Success: true } v ? v.Groups["v"].Value : null;
			var version = versionValue is null ? "" : " " + versionValue;
			int line = file.LineOf( m.Index );
			if ( verdict.Verdict.Equals( "allow", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( verdict.Versions.Count == 0 || versionValue is not null && verdict.Versions.Contains( versionValue, StringComparer.OrdinalIgnoreCase ) ) continue;
				output.Add( new Finding( Def.Id, Severity.Error, file.Path, line,
					$"{id}{(versionValue is null ? " with no version" : version)}: its license was reviewed for {string.Join( ", ", verdict.Versions )} only; check this version's nuget.org metadata and add it to the verdict's versions", Evidence( file.Line( line ) ) ) );
				continue;
			}

			var severity = verdict.Verdict.Equals( "warn", StringComparison.OrdinalIgnoreCase ) ? Severity.Warning : Severity.Error;
			var license = string.IsNullOrEmpty( verdict.License ) ? "" : $" (license: {verdict.License})";
			output.Add( new Finding( Def.Id, severity, file.Path, line, $"{id}{version}{license}: {verdict.Note}", Evidence( file.Line( line ) ) ) );
		}
	}
}

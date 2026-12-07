using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Frtbox.Audit;

public enum Severity { Error, Warning }

public sealed record Finding( string RuleId, Severity Severity, string Path, int Line, string Message, string? Evidence );

// Parse rejects anything that would silently switch a check off: unknown fields and kinds, bad regexes and globs, unknown verdicts and allow kinds.
public sealed class RuleSet
{
	// The audit's own sources contain every pattern.
	public List<string> ContentExclude { get; set; } = [];
	public string DependencyIndex { get; set; } = "game/thirdpartylegalnotices/dependency_index.json";
	public string LicensesDir { get; set; } = "game/thirdpartylegalnotices/licenses";
	public string ProvenanceManifest { get; set; } = "game/thirdpartylegalnotices/asset_provenance.json";

	public string AssetRedirects { get; set; } = "game/core/asset_redirects.json";

	public List<string> OpenLicenses { get; set; } = [];

	// The Steamworks SDK exception.
	public List<string> SteamworksComponents { get; set; } = [];

	public Dictionary<string, List<string>> Languages { get; set; } = [];

	public List<RuleDef> Rules { get; set; } = [];
	public BuildConfig Build { get; set; } = new();

	[JsonIgnore] public string Text { get; private set; } = "";

	static readonly JsonSerializerOptions Options = new()
	{
		PropertyNameCaseInsensitive = true,
		ReadCommentHandling = JsonCommentHandling.Skip,
		AllowTrailingCommas = true,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		Converters = { new JsonStringEnumConverter( JsonNamingPolicy.CamelCase, allowIntegerValues: false ) },
	};

	public static RuleSet Load( string path ) => Parse( File.ReadAllText( path ) );

	public static RuleSet Parse( string json )
	{
		var set = JsonSerializer.Deserialize<RuleSet>( json, Options ) ?? throw new InvalidDataException( "rules file is empty" );
		set.Text = json;
		set.Validate();
		return set;
	}

	void Validate()
	{
		Globs( "contentExclude", ContentExclude );
		foreach ( var (lang, _) in Languages )
			if ( !Enum.TryParse<Lang>( lang, true, out _ ) ) throw new InvalidDataException( $"unknown language '{lang}'" );

		var seen = new HashSet<string>();
		foreach ( var r in Rules )
		{
			if ( string.IsNullOrWhiteSpace( r.Id ) ) throw new InvalidDataException( "a rule has no id" );
			if ( !seen.Add( r.Id ) ) throw new InvalidDataException( $"duplicate rule id {r.Id}" );
			if ( string.IsNullOrWhiteSpace( r.Explanation ) ) throw new InvalidDataException( $"rule {r.Id} has no explanation" );
			if ( !RuleDef.Kinds.Contains( r.Kind ) ) throw new InvalidDataException( $"rule {r.Id} has unknown kind '{r.Kind}'" );
			if ( r.Kind == "content" && r.Regex.Count == 0 ) throw new InvalidDataException( $"content rule {r.Id} has no regex" );
			if ( r.Kind == "art-reference" && r.Prefixes.Count + r.SharedPrefixes.Count == 0 ) throw new InvalidDataException( $"rule {r.Id} has no prefixes" );
			if ( r.Kind is "path" or "provenance" or "build-compiled" or "build-art" && r.Patterns.Count == 0 )
				throw new InvalidDataException( $"rule {r.Id} has no patterns" );
			if ( r.Kind == "descriptor-sources" && ( r.SourceExtensions.Count == 0 || r.Scopes.All( s => s.Include.Count == 0 ) ) )
				throw new InvalidDataException( $"rule {r.Id} needs sourceExtensions and a scope include naming the descriptor files" );

			var where = $"rule {r.Id}";
			Globs( where, r.Patterns );
			Globs( where, r.Exclude );
			Globs( where, r.ArtRoots.Select( x => x + "/**" ) );
			foreach ( var s in r.Scopes )
			{
				Globs( where, s.Include );
				Globs( where, s.Exclude );
				foreach ( var key in s.SkipKeys.Where( k => !Scope.SkippableKeys.Contains( k ) ) )
					throw new InvalidDataException( $"{where}: skipKeys may name only {string.Join( " and ", Scope.SkippableKeys )}, not '{key}'" );
			}
			Regexes( where, r.Regex.Concat( r.SkipLineIf ).Concat( r.LicenseHints.Keys ) );
			Globs( where, r.Reviewed.Select( e => e.Path ).Where( p => !string.IsNullOrWhiteSpace( p ) ) );
			foreach ( var prefix in r.Prefixes.Concat( r.SharedPrefixes ) )
				if ( string.IsNullOrWhiteSpace( prefix ) || prefix.Contains( '/' ) is false || prefix.EndsWith( '/' ) )
					throw new InvalidDataException( $"{where}: prefix '{prefix}' must be a folder path like models/sbox, without a trailing slash" );
			foreach ( var id in r.SkipIfFlaggedBy )
				if ( !Rules.Any( x => x.Id == id ) ) throw new InvalidDataException( $"{where}: skipIfFlaggedBy names unknown rule {id}" );
			foreach ( var p in r.Packages )
			{
				if ( !PackageVerdict.Verdicts.Contains( p.Verdict ) ) throw new InvalidDataException( $"{where}: package {p.Id} has unknown verdict '{p.Verdict}' (deny, warn or allow)" );
				if ( p.Versions.Count > 0 && p.Verdict != "allow" ) throw new InvalidDataException( $"{where}: package {p.Id} lists versions, which only an allow verdict takes" );
				if ( p.Versions.Any( string.IsNullOrWhiteSpace ) ) throw new InvalidDataException( $"{where}: package {p.Id} lists a blank version" );
				Globs( where, [p.Id] );
			}
		}

		Globs( "build.binaryPatterns", Build.BinaryPatterns );
		Globs( "build.devOutput", Build.DevOutput );
		// Rooted and below a named folder: a bare name or **/x would leave the same name out of an export too
		if ( Build.DevOutput.FirstOrDefault( p => !p.Replace( '\\', '/' ).Contains( '/' ) || p.TrimStart( '/' ).StartsWith( "**" ) ) is { } loose )
			throw new InvalidDataException( $"build.devOutput: '{loose}' isn't rooted under a named folder" );
		foreach ( var d in Build.Deny )
		{
			if ( string.IsNullOrWhiteSpace( d.Reason ) ) throw new InvalidDataException( "build.deny entry has no reason" );
			if ( d.Patterns.Count == 0 && d.Company is null ) throw new InvalidDataException( $"build.deny entry '{d.Reason}' has neither patterns nor company" );
			Globs( "build.deny", d.Patterns );
			if ( d.Company is not null ) Regexes( "build.deny", [d.Company] );
			foreach ( var e in d.Except )
			{
				if ( string.IsNullOrWhiteSpace( e.Project ) || string.IsNullOrWhiteSpace( e.Company ) || string.IsNullOrWhiteSpace( e.Product ) || string.IsNullOrWhiteSpace( e.Note ) )
					throw new InvalidDataException( $"build.deny entry '{d.Reason}': an exception needs project, company, product and note" );
				if ( !e.Company.StartsWith( '^' ) || !e.Company.EndsWith( '$' ) || !e.Product.StartsWith( '^' ) || !e.Product.EndsWith( '$' ) )
					throw new InvalidDataException( $"build.deny entry '{d.Reason}': an exception's company and product must be anchored (^...$), so they name exact values" );
				Regexes( "build.deny", [e.Company, e.Product] );
			}
		}
		foreach ( var a in Build.Allow )
		{
			var where = $"build.allow entry {a.Component ?? a.Kind}";
			if ( !AllowEntry.Kinds.Contains( a.Kind ) ) throw new InvalidDataException( $"{where}: unknown kind '{a.Kind}' (component, own, steamworks, forwarder, game or game-code)" );
			if ( a.Kind == "game" && string.IsNullOrWhiteSpace( a.Launches ) ) throw new InvalidDataException( $"{where}: kind game needs the assembly it launches" );
			if ( a.Kind != "game" && a.Launches is not null ) throw new InvalidDataException( $"{where}: only kind game takes launches" );
			if ( a.Kind == "forwarder" && (a.Company is null || a.Product is null) ) throw new InvalidDataException( $"{where}: kind forwarder needs a company and a product" );
			if ( a.Kind != "forwarder" && a.Product is not null ) throw new InvalidDataException( $"{where}: only kind forwarder takes a product" );
			if ( a.Product is not null ) Regexes( where, [a.Product] );
			if ( a.Kind == "component" && string.IsNullOrWhiteSpace( a.Component ) ) throw new InvalidDataException( $"{where}: kind component needs a component name" );
			if ( a.Kind != "component" && a.Component is not null ) throw new InvalidDataException( $"{where}: only kind component takes a component name" );
			if ( a.Patterns.Count == 0 ) throw new InvalidDataException( $"{where}: no patterns" );
			Globs( where, a.Patterns );
			if ( a.Company is not null ) Regexes( where, [a.Company] );
			foreach ( var h in a.Sha256 )
				if ( !System.Text.RegularExpressions.Regex.IsMatch( h, "^[0-9a-f]{64}$" ) ) throw new InvalidDataException( $"{where}: '{h}' is not a lowercase SHA-256" );
		}
	}

	static void Globs( string where, IEnumerable<string> patterns )
	{
		foreach ( var p in patterns )
		{
			try { _ = new Glob( p ); }
			catch ( ArgumentException e ) { throw new InvalidDataException( $"{where}: {e.Message}" ); }
		}
	}

	static void Regexes( string where, IEnumerable<string> patterns )
	{
		foreach ( var p in patterns )
		{
			try { _ = new Regex( p ); }
			catch ( ArgumentException e ) { throw new InvalidDataException( $"{where}: bad regex '{p}': {e.Message}" ); }
		}
	}

	public RuleDef? Find( string id ) => Rules.FirstOrDefault( r => r.Id == id );

	public bool IsOpenLicense( string? expression ) => LicenseExpression.IsOpen( expression, OpenLicenses );

	public int LineOf( string? ruleId, string value )
	{
		int from = 0;
		if ( ruleId is not null )
		{
			var m = System.Text.RegularExpressions.Regex.Match( Text, $"\"id\"\\s*:\\s*\"{System.Text.RegularExpressions.Regex.Escape( ruleId )}\"" );
			if ( m.Success ) from = m.Index;
		}
		int i = Text.IndexOf( JsonSerializer.Serialize( value ).Replace( "\\u0026", "&" ), from, StringComparison.Ordinal );
		return i < 0 ? 0 : 1 + Text.AsSpan( 0, i ).Count( '\n' );
	}
}

public sealed class RuleDef
{
	public static readonly HashSet<string> Kinds =
	[
		"path", "content", "copyright-review", "nuget", "art-reference", "descriptor-sources",
		"provenance", "provenance-manifest", "index-license", "index-notice", "index-ships", "unused-pattern",
		"build-denied", "build-unlisted", "build-component", "build-hash", "build-compiled", "build-art", "build-opaque",
		"build-notice-missing", "build-notice-extra",
	];

	public string Id { get; set; } = "";
	public string Kind { get; set; } = "";
	public Severity Severity { get; set; } = Severity.Error;
	public string Explanation { get; set; } = "";

	public string? Message { get; set; }

	public List<string> Patterns { get; set; } = [];

	public List<string> Exclude { get; set; } = [];

	public bool OnlyBinary { get; set; }

	public List<string> Regex { get; set; } = [];
	public bool IgnoreCase { get; set; }
	public List<Scope> Scopes { get; set; } = [];
	public bool PerFile { get; set; }
	public bool Redact { get; set; }

	public List<ReviewedHeader> Reviewed { get; set; } = [];

	// Only to make a finding's message helpful; a hint is never a verdict.
	public Dictionary<string, string> LicenseHints { get; set; } = [];

	public List<string> SkipLineIf { get; set; } = [];
	public int HeaderLines { get; set; } = 80;

	public List<PackageVerdict> Packages { get; set; } = [];

	public List<string> SkipIfFlaggedBy { get; set; } = [];

	public List<string> Prefixes { get; set; } = [];

	public List<string> SharedPrefixes { get; set; } = [];

	public List<string> ArtRoots { get; set; } = [];

	public List<string> SourceExtensions { get; set; } = [];

	public Dictionary<string, List<string>> Aliases { get; set; } = [];
}

public sealed class Scope
{
	public List<string> Include { get; set; } = [];
	public List<string> Exclude { get; set; } = [];
	public List<Ctx> Contexts { get; set; } = [Ctx.Code, Ctx.String];

	public List<string> SkipKeys { get; set; } = [];

	// Legal attribution only, so a rules edit cannot hide a Comment or Statement.
	public static readonly IReadOnlyList<string> SkippableKeys = ["Author", "Copyright"];
}

public sealed class PackageVerdict
{
	public static readonly HashSet<string> Verdicts = ["deny", "warn", "allow"];

	public string Id { get; set; } = "";

	public string Verdict { get; set; } = "deny";
	public string License { get; set; } = "";
	public string Note { get; set; } = "";

	public List<string> Versions { get; set; } = [];
}

public sealed class BuildConfig
{
	public List<string> BinaryPatterns { get; set; } = [];
	public List<DenyEntry> Deny { get; set; } = [];
	public List<AllowEntry> Allow { get; set; } = [];

	public List<string> DevOutput { get; set; } = [];
}

public sealed class DenyEntry
{
	public List<string> Patterns { get; set; } = [];

	public string? Company { get; set; }
	public string Reason { get; set; } = "";

	public List<DenyException> Except { get; set; } = [];
}

public sealed class DenyException
{
	public string Project { get; set; } = "";
	public string Company { get; set; } = "";
	public string Product { get; set; } = "";
	public string Note { get; set; } = "";
}

public sealed class AllowEntry
{
	public static readonly HashSet<string> Kinds = ["component", "own", "steamworks", "forwarder", "game", "game-code"];

	public List<string> Patterns { get; set; } = [];

	public string Kind { get; set; } = "component";

	public string? Component { get; set; }

	public string? Company { get; set; }

	public string? Launches { get; set; }

	public string? Product { get; set; }

	public List<string> Sha256 { get; set; } = [];
}

public sealed class ReviewedHeader
{
	public string Path { get; set; } = "";
	public string License { get; set; } = "";
	public string Evidence { get; set; } = "";
}

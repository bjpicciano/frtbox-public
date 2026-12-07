using System.Collections.Concurrent;

namespace Frtbox.Audit;

public sealed class RepoAuditor
{
	readonly RuleSet rules;
	readonly IRepoSource repo;
	readonly Func<RuleDef, bool> enabled;

	public RepoAuditor( RuleSet rules, IRepoSource repo, Func<RuleDef, bool>? enabled = null )
	{
		this.rules = rules;
		this.repo = repo;
		this.enabled = enabled ?? ( _ => true );
	}

	public int FilesChecked { get; private set; }

	static readonly HashSet<string> TextKinds = ["content", "copyright-review", "nuget", "art-reference", "descriptor-sources"];

	public string RulesPath { get; init; } = "engine/Tools/FrtboxAudit/rules.json";

	// Git's verdict, so a binary saved under a text extension (a DLL named data.json) is still a binary.
	static bool IsBinary( RepoFile f ) => f.IsBinary;

	public List<Finding> Run()
	{
		var files = repo.Files.ToList();
		FilesChecked = files.Count;
		var active = rules.Rules.Where( r => enabled( r ) ).ToList();
		var assets = new AssetIndex( files.Select( f => f.Path ) );

		var findings = new List<Finding>();
		var redirects = LoadRedirects( active, findings );
		var flagged = new Dictionary<string, HashSet<string>>();

		// Path rules run even when filtered out, because provenance skips the files they own; only enabled ones report.
		foreach ( var rule in rules.Rules.Where( r => r.Kind == "path" ) )
		{
			bool report = enabled( rule );
			var patterns = new GlobSet( rule.Patterns );
			var exclude = new GlobSet( rule.Exclude );
			var hit = flagged[rule.Id] = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var f in files )
			{
				if ( exclude.IsMatch( f.Path ) || ( rule.OnlyBinary && !IsBinary( f ) ) ) continue;
				var g = patterns.FirstMatch( f.Path );
				if ( g is null ) continue;
				hit.Add( f.Path );
				if ( report ) findings.Add( new Finding( rule.Id, rule.Severity, f.Path, 0, ( rule.Message ?? "tracked file matches {match}" ).Replace( "{match}", g.Pattern ), null ) );
			}
		}

		var unused = rules.Rules.FirstOrDefault( r => r.Kind == "unused-pattern" );
		Func<RuleDef, bool> checks = unused is not null && enabled( unused ) ? _ => true : enabled;

		// A copyright review also runs when only its selectors are checked: an entry that covers no triggered file is stale.
		IEnumerable<RuleDef> reviewsChecked = unused is null ? [] : rules.Rules.Where( r => r.Kind == "copyright-review" && checks( r ) );
		var textRules = TextRulesFor( active.Concat( reviewsChecked ).Distinct().ToList(), assets, redirects );
		var contentExclude = new GlobSet( rules.ContentExclude );
		findings.AddRange( RunTextRules( files.Where( f => !contentExclude.IsMatch( f.Path ) ).ToList(), textRules, active ) );
		var reviews = textRules.OfType<CopyrightReviewRule>().ToList();
		foreach ( var review in reviews.Where( r => enabled( r.Def ) ) ) findings.AddRange( review.LedgerProblems( rules, RulesPath ) );

		foreach ( var rule in active )
		{
			switch ( rule.Kind )
			{
				case "provenance": findings.AddRange( CheckProvenance( rule, files, flagged ) ); break;
				case "provenance-manifest": findings.AddRange( CheckManifest( rule, files ) ); break;
				case "index-license": findings.AddRange( CheckIndex( rule, notice: false ) ); break;
				case "index-notice": findings.AddRange( CheckIndex( rule, notice: true ) ); break;
				case "index-ships": findings.AddRange( CheckShips( rule ) ); break;
				case "art-reference":
					foreach ( var folder in ArtReferenceRule.UncoveredFolders( rule, assets ) )
						findings.Add( new Finding( rule.Id, Severity.Warning, RulesPath, rules.LineOf( null, rule.Id ),
							$"Facepunch art folder '{folder}' is under no prefix or sharedPrefix of this rule, so references to it are not checked", null ) );
					break;
			}
		}

		// A run filtered to other rules still checks the selected rules' selectors, so a mistyped scope cannot switch a rule off unseen.
		if ( unused is not null ) findings.AddRange( CheckUnusedPatterns( unused, files, checks, reviews ) );

		return Sort( findings, rules );
	}

	// An unused include switches a rule off unseen (a mistyped *.csporj), so it is an error; detection patterns are not checked, matching nothing is their goal.
	IEnumerable<Finding> CheckUnusedPatterns( RuleDef self, List<RepoFile> files, Func<RuleDef, bool> checks, List<CopyrightReviewRule> reviews )
	{
		bool Used( string pattern )
		{
			var g = new Glob( pattern );
			return files.Any( f => g.IsMatch( f.Path ) );
		}

		Finding Unused( string? ruleId, string field, string pattern, Severity severity ) =>
			new( self.Id, severity, RulesPath, rules.LineOf( ruleId, pattern ), $"{( ruleId is null ? "" : ruleId + " " )}{field} '{pattern}' matches no tracked file", null );

		var selected = rules.Rules.Where( r => !r.Kind.StartsWith( "build-" ) && checks( r ) ).ToList();
		if ( selected.Any( r => TextKinds.Contains( r.Kind ) ) )
			foreach ( var p in rules.ContentExclude.Where( p => !Used( p ) ) ) yield return Unused( null, "contentExclude", p, Severity.Warning );
		foreach ( var r in selected )
		{
			foreach ( var p in r.Exclude.Where( p => !Used( p ) ) ) yield return Unused( r.Id, "exclude", p, Severity.Warning );
			foreach ( var s in r.Scopes )
			{
				foreach ( var p in s.Include.Where( p => !Used( p ) ) ) yield return Unused( r.Id, "scope include", p, Severity.Error );
				foreach ( var p in s.Exclude.Where( p => !Used( p ) ) ) yield return Unused( r.Id, "scope exclude", p, Severity.Warning );
			}
			foreach ( var root in r.ArtRoots.Where( root => !Used( root + "/**" ) ) ) yield return Unused( r.Id, "art root", root, Severity.Error );
			if ( reviews.FirstOrDefault( x => x.Def == r ) is not { } review ) continue;
			foreach ( var e in r.Reviewed.Where( e => !string.IsNullOrWhiteSpace( e.Path ) ) )
			{
				var g = new Glob( e.Path );
				if ( !review.Triggered.Keys.Any( g.IsMatch ) )
					yield return new Finding( self.Id, Severity.Error, RulesPath, rules.LineOf( r.Id, e.Path ), $"{r.Id} reviewed entry '{e.Path}' covers no file with a copyright trigger", null );
			}
		}
	}

	public static List<Finding> Sort( List<Finding> findings, RuleSet rules )
	{
		var order = rules.Rules.Select( ( r, i ) => (r.Id, i) ).ToDictionary( x => x.Id, x => x.i );
		return findings
			.OrderBy( f => order.GetValueOrDefault( f.RuleId, int.MaxValue ) )
			.ThenBy( f => f.Path, StringComparer.Ordinal )
			.ThenBy( f => f.Line )
			.ToList();
	}

	// With the rules they skip by (skipIfFlaggedBy), so --rule gives the same findings as a full run.
	List<TextRule> TextRulesFor( List<RuleDef> wanted, AssetIndex assets, AssetRedirects redirects ) =>
		wanted.Concat( wanted.SelectMany( r => r.SkipIfFlaggedBy ).Select( rules.Find ).OfType<RuleDef>() ).Distinct()
			.Where( r => TextKinds.Contains( r.Kind ) )
			.Select( r => TextRule.Create( r, rules, assets, redirects ) )
			.OrderBy( r => r.Order )
			.ToList();

	List<Finding> RunTextRules( List<RepoFile> files, List<TextRule> textRules, List<RuleDef> active )
	{
		var reported = active.Select( r => r.Id ).ToHashSet();
		if ( textRules.Count == 0 ) return [];

		var bag = new ConcurrentBag<List<Finding>>();
		var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min( 4, Environment.ProcessorCount ) };
		Parallel.ForEach( files, options, f =>
		{
			if ( IsBinary( f ) ) return;
			var lang = SourceLexer.LanguageFor( f.Path, rules.Languages );

			var applicable = textRules.Select( r => (Rule: r, Scope: r.ScopeFor( f.Path )) ).Where( x => x.Scope is not null ).ToList();
			if ( applicable.Count == 0 ) return;

			var text = repo.ReadText( f.Path );
			if ( text is null ) return;

			var file = new TextFile( f.Path, text, lang );
			var local = new List<Finding>();
			foreach ( var (rule, scope) in applicable ) rule.Check( file, scope!, local );
			if ( local.Count > 0 ) bag.Add( local );
		} );
		return bag.SelectMany( x => x ).Where( f => reported.Contains( f.RuleId ) ).ToList();
	}

	AssetRedirects LoadRedirects( List<RuleDef> active, List<Finding> findings )
	{
		var text = repo.ReadText( rules.AssetRedirects );
		if ( text is null ) return AssetRedirects.Empty;
		try
		{
			return AssetRedirects.Parse( text );
		}
		catch ( Exception e ) when ( e is InvalidDataException or System.Text.Json.JsonException )
		{
			foreach ( var rule in active.Where( r => r.Kind == "art-reference" ) )
				findings.Add( new Finding( rule.Id, Severity.Error, rules.AssetRedirects, 0, $"asset redirect table does not parse, so it covers no reference: {e.Message}", null ) );
			return AssetRedirects.Empty;
		}
	}

	ProvenanceManifest LoadManifest( out Finding? error, RuleDef rule )
	{
		error = null;
		var text = repo.ReadText( rules.ProvenanceManifest );
		if ( text is null ) return ProvenanceManifest.Empty;
		try
		{
			return ProvenanceManifest.Parse( text );
		}
		catch ( Exception e )
		{
			error = new Finding( rule.Id, Severity.Error, rules.ProvenanceManifest, 0, $"provenance manifest does not parse: {e.Message}", null );
			return ProvenanceManifest.Empty;
		}
	}

	bool IsValidEntry( ProvenanceManifest.Entry e ) => e.IsComplete && rules.IsOpenLicense( e.License ) && IsGlob( e.Path! ) && Glob.IsSpecific( e.Path! );

	static bool IsGlob( string pattern )
	{
		try { _ = new Glob( pattern ); return true; }
		catch ( ArgumentException ) { return false; }
	}

	IEnumerable<Finding> CheckProvenance( RuleDef rule, List<RepoFile> files, Dictionary<string, HashSet<string>> flagged )
	{
		var manifest = LoadManifest( out _, rule );
		var covered = new GlobSet( manifest.Entries.Where( IsValidEntry ).Select( e => e.Path! ) );
		var art = new GlobSet( rule.Patterns );
		var exclude = new GlobSet( rule.Exclude );
		var skip = rule.SkipIfFlaggedBy.Select( id => flagged.GetValueOrDefault( id ) ).OfType<HashSet<string>>().ToList();

		foreach ( var f in files )
		{
			if ( exclude.IsMatch( f.Path ) || skip.Any( s => s.Contains( f.Path ) ) ) continue;
			var isArt = art.IsMatch( f.Path );
			if ( !isArt && !IsBinary( f ) ) continue;
			if ( covered.IsMatch( f.Path ) ) continue;
			var kind = isArt ? $"art asset ({Path.GetExtension( f.Path )})" : "binary file";
			yield return new Finding( rule.Id, rule.Severity, f.Path, 0, rule.Message?.Replace( "{match}", kind ) ?? $"{kind} with no entry in {rules.ProvenanceManifest}", null );
		}
	}

	IEnumerable<Finding> CheckManifest( RuleDef rule, List<RepoFile> files )
	{
		var manifest = LoadManifest( out var error, rule );
		if ( error is not null ) { yield return error; yield break; }

		var path = rules.ProvenanceManifest;
		foreach ( var e in manifest.Entries )
		{
			if ( !e.IsComplete )
			{
				yield return new Finding( rule.Id, rule.Severity, path, e.Line, $"entry '{e.Path}' needs Path, Origin, Author and License", null );
				continue;
			}
			if ( !rules.IsOpenLicense( e.License ) )
			{
				yield return new Finding( rule.Id, rule.Severity, path, e.Line, $"entry '{e.Path}' has license '{e.License}', which is not on the open-license list", null );
				continue;
			}
			if ( !IsGlob( e.Path! ) )
			{
				yield return new Finding( rule.Id, rule.Severity, path, e.Line, $"entry '{e.Path}' is not a valid glob", null );
				continue;
			}
			if ( !Glob.IsSpecific( e.Path! ) )
			{
				// An extension or a top-level folder alone would cover a disguised binary anywhere below it.
				yield return new Finding( rule.Id, rule.Severity, path, e.Line, $"entry '{e.Path}' is too broad: give a file by its path from the root, or a folder at least three literal levels deep", null );
				continue;
			}
			var g = new Glob( e.Path! );
			if ( !files.Any( f => g.IsMatch( f.Path ) ) )
				yield return new Finding( rule.Id, Severity.Warning, path, e.Line, $"entry '{e.Path}' matches no tracked file", null );
		}
	}

	static (DependencyIndex? Index, string? Error) TryParseIndex( string text )
	{
		try { return (DependencyIndex.Parse( text ), null); }
		catch ( Exception e ) { return (null, e.Message); }
	}

	// Checked here rather than per build: which binaries a build holds depends on its platform and kind.
	IEnumerable<Finding> CheckShips( RuleDef rule )
	{
		var text = repo.ReadText( rules.DependencyIndex );
		if ( text is null || TryParseIndex( text ).Index is not { } index ) yield break;

		var content = repo.Files.Where( f => f.Path.StartsWith( "game/", StringComparison.Ordinal ) ).Select( f => f.Path[5..] ).ToList();
		var assemblies = BuildAuditor.OwnAssemblies( repo ).Values.SelectMany( a => new[] { a + ".dll", a + ".exe" } ).ToList();
		var listed = rules.Build.Allow.Where( a => a.Kind is not ("own" or "game" or "game-code") ).SelectMany( a => a.Patterns ).ToList();
		var allowed = listed.Select( p => new Glob( p ) ).ToList();
		var examples = listed.SelectMany( Expand ).Select( p => p.Replace( "**/", "" ).Replace( "*", "" ).Replace( "?", "x" ) ).ToList();

		foreach ( var c in index.Components )
		{
			foreach ( var pattern in c.Ships )
			{
				string? problem;
				try
				{
					var glob = new Glob( pattern );
					if ( pattern.StartsWith( "bin/", StringComparison.Ordinal ) )
					{
						var name = pattern[( pattern.LastIndexOf( '/' ) + 1 )..];
						var file = new Glob( name );
						var literal = name.IndexOfAny( ['*', '?', '{'] ) < 0;
						var known = assemblies.Any( file.IsMatch ) || ( literal ? allowed.Any( a => a.IsMatch( name ) ) : examples.Any( file.IsMatch ) );
						problem = known ? null : $"names {name}, which none of our projects builds and build.allow doesn't list";
					}
					else problem = content.Any( glob.IsMatch ) ? null : "matches no tracked file under game/";
				}
				catch ( ArgumentException e ) { problem = e.Message; }

				if ( problem is not null )
					yield return new Finding( rule.Id, rule.Severity, rules.DependencyIndex, c.Line, $"{c.Name}: Ships '{pattern}' {problem}", null );
			}
		}
	}

	static IEnumerable<string> Expand( string pattern )
	{
		var open = pattern.IndexOf( '{' );
		if ( open < 0 ) { yield return pattern; yield break; }
		int depth = 0, close = -1;
		for ( int i = open; i < pattern.Length && close < 0; i++ )
		{
			if ( pattern[i] == '{' ) depth++;
			else if ( pattern[i] == '}' && --depth == 0 ) close = i;
		}
		if ( close < 0 ) { yield return pattern; yield break; }

		var parts = new List<string>();
		int start = open + 1;
		depth = 0;
		for ( int i = open + 1; i < close; i++ )
		{
			if ( pattern[i] == '{' ) depth++;
			else if ( pattern[i] == '}' ) depth--;
			else if ( pattern[i] == ',' && depth == 0 ) { parts.Add( pattern[start..i] ); start = i + 1; }
		}
		parts.Add( pattern[start..close] );
		foreach ( var part in parts )
			foreach ( var rest in Expand( pattern[..open] + part + pattern[( close + 1 )..] ) )
				yield return rest;
	}

	IEnumerable<Finding> CheckIndex( RuleDef rule, bool notice )
	{
		var text = repo.ReadText( rules.DependencyIndex );
		if ( text is null )
		{
			yield return new Finding( rule.Id, rule.Severity, rules.DependencyIndex, 0, "dependency index is missing", null );
			yield break;
		}

		var (index, error) = TryParseIndex( text );
		if ( index is null )
		{
			yield return new Finding( rule.Id, rule.Severity, rules.DependencyIndex, 0, $"dependency index does not parse: {error}", null );
			yield break;
		}

		var tracked = new HashSet<string>( repo.Files.Select( f => f.Path ), StringComparer.OrdinalIgnoreCase );
		foreach ( var c in index.Components )
		{
			if ( rules.SteamworksComponents.Contains( c.Name, StringComparer.OrdinalIgnoreCase ) ) continue;
			if ( notice )
			{
				var file = $"{rules.LicensesDir.TrimEnd( '/' )}/{DependencyIndex.LicenseSlug( c )}";
				if ( !tracked.Contains( file ) )
					yield return new Finding( rule.Id, rule.Severity, rules.DependencyIndex, c.Line, $"{c.Name}: license text {file} is missing", null );
			}
			else if ( !rules.IsOpenLicense( c.License ) )
			{
				yield return new Finding( rule.Id, rule.Severity, rules.DependencyIndex, c.Line, $"{c.Name}: license '{c.License}' is not on the open-license list", null );
			}
		}
	}
}

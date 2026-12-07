using Frtbox.Audit;

const string Usage = """
	usage: dotnet run --project engine/Tools/FrtboxAudit -- <mode> [options]

	modes:
	  repo           audit the files git tracks
	  build <dir>    audit a build or export output directory

	options:
	  --root <dir>   repo root (default: the git checkout containing the current directory)
	  --rules <file> rules file (default: <root>/engine/Tools/FrtboxAudit/rules.json)
	  --rule <id>    only run this rule (repeatable; a trailing * matches a prefix, e.g. service.*)
	  --summary      print counts per rule only
	  --json         print machine-readable JSON
	  --limit <n>    findings shown per rule in the text report (default 20, 0 = all)
	  --baseline <report.json>
	                 report and fail on only the findings that a previous --json report (e.g. one made on main) does not have

	exit code: 0 when there are no violations (warnings allowed), 1 when there are, 2 on a usage or setup error.
	""";

try
{
	return Run( args );
}
catch ( Exception e ) when ( e is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException )
{
	Console.Error.WriteLine( $"frtbox audit: {e.Message}" );
	return 2;
}

static int Run( string[] args )
{
	Console.OutputEncoding = System.Text.Encoding.UTF8;
	string? mode = null, buildDir = null, root = null, rulesPath = null, baselinePath = null;
	bool summary = false, json = false;
	int limit = 20;
	var only = new List<string>();

	for ( int i = 0; i < args.Length; i++ )
	{
		string Next() => i + 1 < args.Length ? args[++i] : throw new InvalidDataException( $"{args[i]} needs a value" );
		switch ( args[i] )
		{
			case "--root": root = Next(); break;
			case "--rules": rulesPath = Next(); break;
			case "--rule": only.Add( Next() ); break;
			case "--baseline": baselinePath = Next(); break;
			case "--summary": summary = true; break;
			case "--json": json = true; break;
			case "--limit": limit = int.TryParse( Next(), out var n ) && n >= 0 ? n : throw new InvalidDataException( "--limit needs a number >= 0" ); break;
			case "-h" or "--help": Console.WriteLine( Usage ); return 0;
			default:
				if ( args[i].StartsWith( "--" ) ) throw new InvalidDataException( $"unknown option {args[i]}\n\n{Usage}" );
				if ( mode is null ) mode = args[i];
				else if ( mode == "build" && buildDir is null ) buildDir = args[i];
				else throw new InvalidDataException( $"unexpected argument {args[i]}\n\n{Usage}" );
				break;
		}
	}

	if ( mode is not ("repo" or "build") ) throw new InvalidDataException( Usage );
	if ( mode == "build" && buildDir is null ) throw new InvalidDataException( "build mode needs a directory" );
	if ( buildDir is not null && !Directory.Exists( buildDir ) ) throw new InvalidDataException( $"build directory {buildDir} does not exist" );

	root ??= GitRepo.FindRoot( Directory.GetCurrentDirectory() ) ?? throw new InvalidDataException( "not inside a git checkout; pass --root" );
	rulesPath ??= Path.Combine( root, "engine", "Tools", "FrtboxAudit", "rules.json" );
	var rules = RuleSet.Load( rulesPath );

	static bool Selects( string o, RuleDef r ) => o.EndsWith( '*' ) ? r.Id.StartsWith( o[..^1], StringComparison.Ordinal ) : r.Id == o;
	bool Enabled( RuleDef r ) => only.Count == 0 || only.Any( o => Selects( o, r ) );
	foreach ( var o in only.Where( o => !Report.RulesFor( rules, mode ).Any( r => Selects( o, r ) ) ) )
		throw new InvalidDataException( $"--rule {o} selects no {mode}-mode rule" );

	var baseline = baselinePath is null ? null : File.ReadAllText( baselinePath );
	var repo = new GitRepo( root );
	List<Finding> findings;
	int files;
	string target;

	if ( mode == "repo" )
	{
		var auditor = new RepoAuditor( rules, repo, Enabled ) { RulesPath = Path.GetRelativePath( root, rulesPath ).Replace( '\\', '/' ) };
		findings = auditor.Run();
		files = auditor.FilesChecked;
		target = root;
	}
	else
	{
		var indexText = repo.ReadText( rules.DependencyIndex ) ?? throw new InvalidDataException( $"{rules.DependencyIndex} is missing" );
		var auditor = new BuildAuditor( rules, buildDir!, DependencyIndex.Parse( indexText ), BuildAuditor.OwnProjectNames( repo ), Enabled, BuildAuditor.OwnAssemblies( repo ) );
		findings = auditor.Run();
		files = auditor.FilesChecked;
		target = Path.GetFullPath( buildDir! );
	}

	int known = 0;
	if ( baseline is not null )
	{
		var fresh = Baseline.NewSince( findings, baseline );
		known = findings.Count - fresh.Count;
		findings = fresh;
	}

	// Rules the filter left out still show when they report on the selected ones (audit.unused-pattern on a selected rule's scopes).
	var shown = Report.RulesFor( rules, mode ).Where( r => Enabled( r ) || findings.Any( f => f.RuleId == r.Id ) ).ToList();
	Console.Write( json ? Report.Json( mode, target, files, shown, findings, known ) + Environment.NewLine
		: summary ? Report.Summary( mode, target, files, shown, findings, known )
		: Report.Text( mode, target, files, shown, findings, limit, known ) );

	return findings.Any( f => f.Severity == Severity.Error ) ? 1 : 0;
}

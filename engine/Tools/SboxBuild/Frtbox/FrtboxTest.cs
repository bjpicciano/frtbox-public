using System.Diagnostics;
using System.Text.RegularExpressions;
using static Facepunch.Constants;

namespace Facepunch.Frtbox;

internal sealed partial class FrtboxTest( bool noBuild = true, string filter = null, bool managedOnly = false, bool updateExpected = false, string[] only = null )
{
	const string Solution = "Sandbox-Engine.slnx";
	const string AddonSolution = "../game/frtbox.slnx";

	const string Excluded = "TestCategory!=LiveBackend";

	const string AllocationCategory = "Allocations";

	internal enum Tier
	{
		Managed,
		Engine,
		QtGlue,
		EndToEnd,
	}

	internal sealed record Traits( Tier Tier = Tier.Managed, bool Lists = false, string Filter = null, string HangTimeout = null, string Require = null, bool AllocationRun = true );

	static readonly Dictionary<string, Traits> Known = new( StringComparer.OrdinalIgnoreCase )
	{
		["Sandbox.Test.Unit"] = new( Lists: true ),
		["Sandbox.Test.Engine"] = new( Tier.Engine, Lists: true, Filter: "FullyQualifiedName!~ContentBuild.", HangTimeout: "5m" ),
		["Sandbox.Test.Integration"] = new( Tier.Engine, Lists: true, HangTimeout: "5m" ),
		["Sandbox.Test.NetSim"] = new( Tier.Engine, Lists: true, HangTimeout: "5m" ),
		["Borealis.Vulkan.Test"] = new( Lists: true, AllocationRun: false ),
		["Frtbox.Test.Client"] = new( Tier.EndToEnd, HangTimeout: "30m", Require: "build" ),
		["Frtbox.Test.Editor"] = new( Tier.EndToEnd, HangTimeout: "45m", Require: "build" ),
		["Frtbox.QtGlue.ToolsTest"] = new( Tier.QtGlue ),
		["Addons"] = new( Tier.Engine ),
	};

	sealed record TestRun( string Project, string Path, string Label, Traits Traits, string Filter, bool Serial = false, bool Graphics = false );

	sealed record Result( TestRun Run, bool Success, string Trx, int Tests );

	internal static List<(string Name, string Path)> Projects( string engineDir )
	{
		var solution = File.ReadAllText( Path.Combine( engineDir, Solution ) );
		return SolutionProject().Matches( solution ).Select( x => x.Groups["path"].Value )
			.Where( x => x.StartsWith( "Tests/", StringComparison.Ordinal ) && File.Exists( Path.Combine( engineDir, x ) )
				&& !Regex.IsMatch( File.ReadAllText( Path.Combine( engineDir, x ) ), @"<IsTestProject>\s*false\s*</IsTestProject>", RegexOptions.IgnoreCase ) )
			.Select( x => (System.IO.Path.GetFileNameWithoutExtension( x ), x) )
			.ToList();
	}

	internal ExitCode Run()
	{
		string rootDir = Directory.GetCurrentDirectory();
		string engineDir = Path.Combine( rootDir, "engine" );
		string gameDir = Path.Combine( rootDir, "game" );

		var projects = Projects( engineDir );
		if ( File.Exists( Path.Combine( engineDir, AddonSolution ) ) ) projects.Add( ("Addons", AddonSolution) );

		var runs = new List<TestRun>();
		foreach ( var (name, path) in projects )
		{
			var traits = Known.GetValueOrDefault( name ) ?? new Traits();
			var skip = traits.Tier == Tier.QtGlue ? "qtglue.py test runs it"
				: only is { Length: > 0 } && !only.Contains( name, StringComparer.OrdinalIgnoreCase ) ? "not named by --project"
				: managedOnly && traits.Tier != Tier.Managed ? "--managed-only"
				: traits.Tier == Tier.Engine && !Backend.CanRunEngineTests ? $"it needs the engine and {Backend.NotBuilt}"
				: null;
			if ( skip is not null )
			{
				Log.Info( $"Skipping {name}: {skip}." );
				continue;
			}
			runs.AddRange( RunsOf( name, path, traits, engineDir ) );
		}

		if ( !noBuild )
		{
			foreach ( var path in runs.Select( x => x.Path ).Distinct() )
			{
				Log.Info( $"Building {path}..." );
				if ( !Utility.RunDotnetCommand( engineDir, $"build \"{path}\" -c Release" ) ) return ExitCode.Failure;
			}
		}

		var trxDir = Path.Combine( gameDir, "logs", "test-results" );
		if ( Directory.Exists( trxDir ) ) Directory.Delete( trxDir, true );
		Directory.CreateDirectory( trxDir );

		// The long tiers first, so they don't decide the run's length by starting last
		var ordered = runs.OrderByDescending( x => x.Traits.Tier is Tier.EndToEnd or Tier.Engine ).ToList();
		var atOnce = Math.Clamp( Environment.ProcessorCount / 4, 1, 8 );
		Log.Info( $"Running {ordered.Count} test processes, {atOnce} at a time..." );

		var printing = new object();
		var results = new System.Collections.Concurrent.ConcurrentBag<Result>();
		Parallel.ForEach( ordered, new ParallelOptions { MaxDegreeOfParallelism = atOnce }, run =>
		{
			var (result, output) = Execute( run, engineDir, gameDir, trxDir );
			results.Add( result );
			lock ( printing )
			{
				Log.Info( "" );
				Log.Info( $"===== {run.Label} ({(result.Success ? "passed" : "failed")}) =====" );
				foreach ( var line in output ) Log.Info( line );
			}
		} );

		var judged = Judge( results.ToList(), rootDir );
		Log.Info( "" );
		foreach ( var result in judged.OrderBy( x => x.Run.Label, StringComparer.Ordinal ) )
		{
			var line = $"test: {result.Run.Label}: {(result.Success ? "passed" : "FAILED")} ({result.Tests} tests)";
			if ( result.Success ) Log.Info( line );
			else Log.Error( line );
		}

		return judged.All( x => x.Success ) ? ExitCode.Success : ExitCode.Failure;
	}

	static IEnumerable<TestRun> RunsOf( string name, string path, Traits traits, string engineDir )
	{
		var testsDir = Path.Combine( engineDir, Path.GetDirectoryName( path ) );
		var isProject = path.EndsWith( ".csproj", StringComparison.OrdinalIgnoreCase );
		var allocations = isProject && traits.AllocationRun && Directory.EnumerateFiles( testsDir, "*.cs", SearchOption.AllDirectories )
			.Where( x => !x.Contains( $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}" ) )
			.Any( x => File.ReadAllText( x ) is var text && (text.Contains( "Allocations.Category" ) || text.Contains( $"\"{AllocationCategory}\"" )) );
		var graphics = isProject && traits.Tier == Tier.Engine ? GraphicsTests.Classes( testsDir ) : [];

		static string Join( params string[] filters ) => string.Join( "&", filters.Where( x => !string.IsNullOrEmpty( x ) ).Select( x => $"({x})" ) );
		var main = Join( traits.Filter, $"TestCategory!={AllocationCategory}", graphics.Count > 0 ? GraphicsTests.Excluding( graphics ) : null );

		yield return new( name, path, name, traits, main );
		if ( allocations ) yield return new( name, path, $"{name} (allocations)", traits, Join( traits.Filter, $"TestCategory={AllocationCategory}" ), Serial: true );
		if ( graphics.Count > 0 ) yield return new( name, path, $"{name} (graphics)", traits, Join( traits.Filter, $"TestCategory!={AllocationCategory}", GraphicsTests.Filter( graphics ) ), Graphics: true );
	}

	(Result Result, List<string> Output) Execute( TestRun run, string engineDir, string gameDir, string trxDir )
	{
		var trxName = new string( run.Label.Select( c => char.IsLetterOrDigit( c ) || c == '.' ? c : '-' ).ToArray() ) + ".trx";
		var trx = run.Path.EndsWith( ".csproj", StringComparison.OrdinalIgnoreCase ) ? Path.Combine( trxDir, trxName ) : null;
		var skipped = run.Traits.Lists ? ExpectedFailures.ContentSkips( ExpectedFailures.Load( Path.GetDirectoryName( engineDir ), ExpectedFailures.Suite( run.Project ) ).Listed ) : [];
		var filters = new[] { Excluded, filter, run.Filter, skipped.Count > 0 ? ExpectedFailures.ExcludeFilter( skipped ) : null }.Where( x => !string.IsNullOrEmpty( x ) );

		var start = new ProcessStartInfo( "dotnet" ) { WorkingDirectory = engineDir, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
		var args = new List<string> { "test", run.Path, "-c", "Release", "--no-build", "--logger", "console;verbosity=minimal", "--filter", string.Join( "&", filters.Select( x => $"({x})" ) ) };
		if ( trx is not null ) args.AddRange( ["--results-directory", trxDir, "--logger", $"trx;LogFileName={trxName}"] );
		if ( run.Traits.HangTimeout is { } hang ) args.AddRange( ["--blame-hang-timeout", hang] );
		if ( run.Serial ) args.AddRange( ["--", TestArguments.SerialRunSetting] );
		foreach ( var arg in args ) start.ArgumentList.Add( arg );

		var engine = run.Traits.Tier == Tier.Engine;
		var require = string.Join( ",", new[] { run.Traits.Require, run.Graphics ? "gpu" : null }.Where( x => x is not null ) );
		var environment = new Dictionary<string, string>
		{
			["FACEPUNCH_ENGINE"] = engine ? gameDir : null,
			["FRTBOX_ENGINE"] = engine ? gameDir : null,
			["FRTBOX_BACKEND_STRICT"] = engine ? "1" : null,
			["FRTBOX_NO_USER_STATE"] = "1",
			["FRTBOX_AUDIO_DEVICE"] = "null",
			["SBOX_TEST_GRAPHICS"] = run.Graphics ? "1" : null,
			["SBOX_TEST_REQUIRE"] = require.Length > 0 ? require : null,
			["DOTNET_TieredCompilation"] = run.Serial ? "0" : null,
		};
		foreach ( var (key, value) in environment )
		{
			if ( value is null ) start.Environment.Remove( key );
			else start.Environment[key] = value;
		}

		var output = new List<string>();
		using var process = new Process { StartInfo = start };
		process.OutputDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( output ) output.Add( e.Data ); };
		process.ErrorDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( output ) output.Add( e.Data ); };
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		if ( !process.WaitForExit( TimeSpan.FromHours( 2 ) ) )
		{
			try { process.Kill( entireProcessTree: true ); } catch ( InvalidOperationException ) { }
			lock ( output ) output.Add( "Killed after two hours." );
		}
		process.WaitForExit();

		var tests = trx is not null && File.Exists( trx ) ? ExpectedFailures.Read( trx ).Results.Count : 0;
		lock ( output ) return (new Result( run, process.ExitCode == 0, trx, tests ), output.ToList());
	}

	List<Result> Judge( List<Result> results, string rootDir )
	{
		var judged = results.ToList();
		var filtered = !string.IsNullOrEmpty( filter );
		foreach ( var suite in results.Where( x => x.Run.Traits.Lists && x.Trx is not null ).GroupBy( x => ExpectedFailures.Suite( x.Run.Project ) ) )
		{
			var all = new Dictionary<string, bool>( StringComparer.Ordinal );
			var completed = true;
			foreach ( var result in suite )
			{
				var (tests, done) = ExpectedFailures.Read( result.Trx );
				// A filter can leave a run nothing to do, and then dotnet test writes no trx
				completed &= done || (result.Success && !File.Exists( result.Trx ));
				foreach ( var (name, passed) in tests ) all[name] = all.TryGetValue( name, out var other ) ? other && passed : passed;
			}

			var (listed, errors) = ExpectedFailures.Load( rootDir, suite.Key );
			foreach ( var name in ExpectedFailures.ContentSkips( listed ) ) listed.Remove( name );

			if ( updateExpected && !filtered && completed )
			{
				var stale = ExpectedFailures.Check( all, listed, filtered: false );
				var gone = stale.NowPassing.Concat( stale.Missing ).ToList();
				foreach ( var (file, names) in ExpectedFailures.Remove( rootDir, suite.Key, gone ) )
					Log.Info( $"--update-expected: removed {names.Count} tests from {ExpectedFailures.Folder}/{file}" );
				foreach ( var name in gone ) listed.Remove( name );
			}
			else if ( updateExpected ) Log.Warning( $"--update-expected left {suite.Key}'s lists as they are: the run was filtered, or a test host crashed or hung." );

			var verdict = ExpectedFailures.Check( all, listed, filtered );
			var failed = all.Count( x => !x.Value );
			Log.Info( $"{suite.Key}: {all.Count - failed} passed, {failed} failed ({failed - verdict.Unexpected.Count} expected){(completed ? "" : ", a test host crashed or hung")}" );
			foreach ( var name in verdict.Unexpected ) Log.Error( $"  unexpected failure: {name} (fix it, or list it in {ExpectedFailures.Folder}/{suite.Key}.<subsystem>.txt with a reason)" );
			foreach ( var name in verdict.NowPassing ) Log.Error( $"  now passes, remove it from its list (--update-expected): {name}" );
			foreach ( var name in verdict.Missing ) Log.Error( $"  listed but no longer exists, remove it from its list (--update-expected): {name}" );
			foreach ( var error in errors ) Log.Error( $"  {error}" );

			var ok = verdict.Success && completed && errors.Count == 0;
			foreach ( var result in suite ) judged[judged.IndexOf( result )] = result with { Success = ok };
		}

		var machine = HardRules.Machine.This();
		for ( int i = 0; i < judged.Count; i++ )
		{
			if ( judged[i].Trx is null ) continue;
			var problems = HardRules.Problems( HardRules.NotRun( judged[i].Trx ), machine );
			foreach ( var problem in problems ) Log.Error( $"{judged[i].Run.Label}: {problem}." );
			if ( problems.Count > 0 ) judged[i] = judged[i] with { Success = false };
		}
		return judged;
	}

	[GeneratedRegex( @"<Project\s+Path=""(?<path>[^""]+\.csproj)""" )]
	private static partial Regex SolutionProject();
}

internal static class TestArguments
{
	public const string SerialRunSetting = "RunConfiguration.DisableParallelization=true";
}

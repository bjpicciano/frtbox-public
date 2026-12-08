using System.Diagnostics;
using System.Text.RegularExpressions;
using static Facepunch.Constants;

namespace Facepunch.Frtbox;

internal sealed partial class FrtboxCheck( bool noBuild )
{
	sealed record Stage( string Name, bool Passed, string Summary, TimeSpan Time, bool Skipped = false );

	readonly List<Stage> stages = new();

	internal ExitCode Run()
	{
		var clock = Stopwatch.StartNew();
		var root = Directory.GetCurrentDirectory();
		var logs = Path.Combine( root, "game", "logs", "check" );
		Directory.CreateDirectory( logs );

		var upstreamClock = Stopwatch.StartNew();
		var (upstreamPassed, upstreamSummary, upstreamDetails) = UpstreamDiff.Compare( root );
		foreach ( var line in upstreamDetails ) Log.Error( line );
		Report( new Stage( "upstream diff", upstreamPassed, upstreamSummary, upstreamClock.Elapsed ) );

		if ( noBuild ) Report( new Stage( "build", true, "skipped (--no-build)", TimeSpan.Zero, Skipped: true ) );
		else Report( Child( root, logs, "build", "build", TimeSpan.FromMinutes( 45 ), BuildSummary ) );

		// The rest need the build; past a failed one they would only report its failure again
		if ( stages[^1].Passed )
		{
			Report( Audit( root, logs ) );
			Report( Child( root, logs, "hard rules", $"test --no-build --filter TestCategory={HardRules.Category}{HardRuleProjects( root )}", TimeSpan.FromMinutes( 30 ), TestSummary ) );
			Report( Child( root, logs, "managed tiers", $"test --no-build --managed-only --filter TestCategory!={HardRules.Category}", TimeSpan.FromMinutes( 40 ), TestSummary ) );
			Report( RenderSmoke( root, logs ) );
		}

		var failed = stages.Where( x => !x.Passed ).Select( x => x.Name ).ToList();
		Log.Info( failed.Count == 0
			? $"check: PASSED in {clock.Elapsed.TotalSeconds:F0}s ({string.Join( ", ", stages.Where( x => !x.Skipped ).Select( x => x.Name ) )})"
			: $"check: FAILED in {clock.Elapsed.TotalSeconds:F0}s: {string.Join( ", ", failed )} (logs in {logs})" );
		return failed.Count == 0 ? ExitCode.Success : ExitCode.Failure;
	}

	static string HardRuleProjects( string root )
	{
		var tests = Path.Combine( root, "engine", "Tests" );
		if ( !Directory.Exists( tests ) ) return "";
		var projects = Directory.EnumerateDirectories( tests )
			.Where( x => File.Exists( Path.Combine( x, $"{Path.GetFileName( x )}.csproj" ) ) )
			.Where( x => Directory.EnumerateFiles( x, "*.cs", SearchOption.AllDirectories )
				.Where( f => !f.Contains( $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}" ) && !f.Contains( $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}" ) )
				.Any( f => File.ReadAllText( f ).Contains( "\"HardRule\"", StringComparison.Ordinal ) ) )
			.Select( Path.GetFileName )
			.Order( StringComparer.Ordinal )
			.ToList();
		return string.Concat( projects.Select( x => $" --project {x}" ) );
	}

	void Report( Stage stage )
	{
		stages.Add( stage );
		var verdict = stage.Skipped ? "skipped" : stage.Passed ? "passed" : "FAILED";
		var line = $"check: {stage.Name,-14} {verdict,-7} {stage.Time.TotalSeconds,5:F0}s  {stage.Summary}";
		if ( stage.Passed ) Log.Info( line );
		else Log.Error( line );
	}

	static Stage Child( string root, string logs, string name, string arguments, TimeSpan timeout, Func<List<string>, bool, string> summary )
	{
		var tool = typeof( FrtboxCheck ).Assembly.Location;
		var log = Path.Combine( logs, $"{name.Replace( ' ', '-' )}.log" );
		var (code, lines, time) = RunLogged( "dotnet", $"\"{tool}\" {arguments}", root, log, timeout );
		return new Stage( name, code == 0, summary( lines, code == 0 ), time );
	}

	static string BuildSummary( List<string> lines, bool passed ) => passed
		? "the solution builds"
		: lines.LastOrDefault( x => x.Contains( " error " ) || x.Contains( "failed" ) )?.Trim() ?? "see the log";

	static string TestSummary( List<string> lines, bool passed )
	{
		var rows = lines.Select( x => RunLine().Match( x ) ).Where( x => x.Success ).ToList();
		var failed = rows.Where( x => x.Groups["result"].Value == "FAILED" ).Select( x => x.Groups["name"].Value ).ToList();
		var ran = $"{rows.Count} test runs, {rows.Sum( x => int.Parse( x.Groups["tests"].Value ) )} tests";
		return passed ? ran : failed.Count > 0 ? $"{ran}; failed: {string.Join( ", ", failed )}" : lines.LastOrDefault( x => x.Length > 0 )?.Trim() ?? "see the log";
	}

	[GeneratedRegex( @"test: (?<name>.+): (?<result>passed|FAILED) \((?<tests>\d+) tests\)" )]
	private static partial Regex RunLine();

	static Stage Audit( string root, string logs )
	{
		var clock = Stopwatch.StartNew();
		var (code, lines, _) = RunLogged( "dotnet", "run --project engine/Tools/FrtboxAudit -- repo", root, Path.Combine( logs, "audit.log" ), TimeSpan.FromMinutes( 15 ) );
		var verdict = lines.LastOrDefault( x => x.StartsWith( "PASS" ) || x.StartsWith( "FAIL" ) ) ?? lines.LastOrDefault( x => x.Length > 0 ) ?? "";
		return new Stage( "audit", code == 0, verdict.Trim(), clock.Elapsed );
	}

	static Stage RenderSmoke( string root, string logs )
	{
		var clock = Stopwatch.StartNew();
		if ( OperatingSystem.IsWindows() )
		{
			var (fetched, _, _) = RunLogged( "python", "engine/Tools/NativeDeps/nativedeps.py fetch lavapipe", root, Path.Combine( logs, "render-smoke-fetch.log" ), TimeSpan.FromMinutes( 20 ) );
			if ( fetched != 0 ) return new Stage( "render smoke", false, "couldn't fetch Lavapipe (render-smoke-fetch.log)", clock.Elapsed );
		}

		var (code, lines, _) = RunLogged( "dotnet", "test engine/Tests/Frtbox.Test.RenderSmoke/Frtbox.Test.RenderSmoke.csproj -c Release --no-build --logger \"console;verbosity=detailed\"", root,
			Path.Combine( logs, "render-smoke.log" ), TimeSpan.FromMinutes( 3 ) );
		var adapter = lines.Select( x => Regex.Match( x, @"render smoke: (?<adapter>.+)$" ) ).FirstOrDefault( x => x.Success )?.Groups["adapter"].Value.Trim();
		// A test that couldn't run (no Lavapipe, no loader) is no pass
		var passed = code == 0 && adapter is not null;
		return new Stage( "render smoke", passed, passed ? $"a frame rendered and read back on {adapter}" : lines.LastOrDefault( x => x.Contains( "Inconclusive" ) || x.Contains( "Failed" ) )?.Trim() ?? "see render-smoke.log", clock.Elapsed );
	}

	static (int Code, List<string> Lines, TimeSpan Time) RunLogged( string exe, string arguments, string root, string log, TimeSpan timeout )
	{
		var clock = Stopwatch.StartNew();
		var lines = new List<string>();
		using var process = new Process();
		process.StartInfo = new ProcessStartInfo( exe, arguments )
		{
			WorkingDirectory = root,
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
		};
		process.StartInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
		process.StartInfo.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
		process.OutputDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( lines ) lines.Add( e.Data ); };
		process.ErrorDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( lines ) lines.Add( e.Data ); };
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		int code;
		if ( !process.WaitForExit( timeout ) )
		{
			try { process.Kill( entireProcessTree: true ); } catch ( InvalidOperationException ) { }
			process.WaitForExit();
			lock ( lines ) lines.Add( $"timed out after {timeout.TotalMinutes:F0} minutes and was stopped" );
			code = -1;
		}
		else
		{
			process.WaitForExit();
			code = process.ExitCode;
		}
		List<string> copy;
		lock ( lines ) copy = lines.ToList();
		if ( log is not null ) File.WriteAllLines( log, copy );
		return (code, copy, clock.Elapsed);
	}
}

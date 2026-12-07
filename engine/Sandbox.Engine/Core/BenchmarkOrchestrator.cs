using Sandbox.Engine.Settings;
using Sandbox.Modals;
using Sandbox.Utility;

namespace Sandbox.Engine;

[SkipHotload]
internal static class BenchmarkOrchestrator
{
	private readonly record struct BenchmarkPackage( string PackageName, Dictionary<string, string> GameSettings = null );

	private static int _currentIndex = 0;

	// Facepunch's benchmark packages came from sbox.game, which is not used; no benchmark package ships, so a run finds none and ends.
	private static readonly List<BenchmarkPackage> _allPackages = new();

	private static List<BenchmarkPackage> _activePackages = new();
	private static string[] _testFilter;
	private static string _repeatArg;
	private static string _durationArg;

	internal static string ExportPath { get; private set; }
	internal static bool IsRunning { get; set; }
	internal static List<BenchmarkTestSummary> Summaries { get; } = new();
	internal static Guid LastBatchId { get; set; }

	private static RenderSettings.VideoModeSnapshot _preRunSnapshot;

	/// <summary>
	/// Called from Bootstrap when running as benchmark.exe. Parses CLI flags and starts the first package.
	/// </summary>
	internal static void InitFromCli()
	{
		var packageNames = ParseFilter( CommandLine.GetSwitch( "+benchmarks", null ) );
		_activePackages = FilterPackages( packageNames );

		_testFilter = ParseFilter( CommandLine.GetSwitch( "+benchmark-tests", null ) );
		_repeatArg = CommandLine.GetSwitch( "+benchmark-repeat", null );
		_durationArg = CommandLine.GetSwitch( "+benchmark-duration", null );
		ExportPath = CommandLine.GetSwitch( "+benchmark-export", null );

		_preRunSnapshot = RenderSettings.Instance.CaptureSnapshot();
		RenderSettings.Instance.ApplySettingsForBenchmarks();

		if ( !TryLoadNextPackage() )
			QuitFromCli();
	}

	internal const int NoResultsExitCode = 3;

	internal static int CliExitCode => Summaries.Count > 0 ? 0 : NoResultsExitCode;

	internal static void QuitFromCli()
	{
		RestoreSettings();

		if ( CliExitCode != 0 )
		{
			var wanted = string.Join( ", ", _activePackages.Select( x => x.PackageName ) );
			var message = string.IsNullOrEmpty( wanted )
				? "No benchmark ran: no benchmark package matches +benchmarks."
				: $"No benchmark ran: none of {wanted} could be loaded, so there are no results.";

			Console.Error.WriteLine( message );
			Log.Error( message );
			Environment.ExitCode = CliExitCode;
		}

		Console.WriteLine( "Quitting" );
		ConVarSystem.Run( "quit" );
	}

	/// <summary>
	/// Starts a benchmark run from within the game. Results panel shown when complete.
	/// </summary>
	internal static void Run( string[] packageFilter = null, string[] testFilter = null )
	{
		IsRunning = true;
		_currentIndex = 0;
		Summaries.Clear();
		LastBatchId = Guid.Empty;
		_testFilter = testFilter?.Length > 0 ? testFilter : null;
		_repeatArg = null;
		_durationArg = null;
		ExportPath = null;

		_activePackages = FilterPackages( packageFilter );

		_preRunSnapshot = RenderSettings.Instance.CaptureSnapshot();
		RenderSettings.Instance.ApplySettingsForBenchmarks();

		if ( !TryLoadNextPackage() )
		{
			// No package matched the filter - nothing will load, so undo the benchmark state we just applied.
			RestoreSettings();
			IsRunning = false;
		}
	}

	private static List<BenchmarkPackage> FilterPackages( string[] packageNames )
	{
		if ( packageNames is not { Length: > 0 } )
			return _allPackages.ToList();

		var wanted = new HashSet<string>( packageNames, StringComparer.OrdinalIgnoreCase );
		return _allPackages.Where( x => wanted.Contains( x.PackageName ) ).ToList();
	}

	internal static void RestoreSettings()
	{
		RenderSettings.Instance.RestoreSnapshot( _preRunSnapshot );
	}

	internal static bool TryLoadNextPackage()
	{
		if ( _currentIndex >= _activePackages.Count ) return false;

		var pkg = _activePackages[_currentIndex];
		var settings = new Dictionary<string, string>( pkg.GameSettings ?? new() );
		if ( _testFilter?.Length > 0 )
			settings["benchmark.tests"] = string.Join( ",", _testFilter );
		if ( !string.IsNullOrEmpty( _repeatArg ) )
			settings["benchmark.repeat"] = _repeatArg;
		if ( !string.IsNullOrEmpty( _durationArg ) )
			settings["benchmark.duration"] = _durationArg;

		// Show the loading screen while the package loads, same as MenuUtility's normal game-open path
		LoadingScreen.IsVisible = true;
		LoadingScreen.Media = null;
		LoadingScreen.Title = "Loading Benchmark";

		LaunchArguments.SetTrustedGameSettings( settings );
		Api.Activity.GameRequested( new( "benchmark", pkg.PackageName ) );
		_ = IGameInstanceDll.Current.LoadGamePackageAsync( pkg.PackageName, GameLoadingFlags.Host, default );
		_currentIndex++;

		return true;
	}

	private static string[] ParseFilter( string value ) =>
		string.IsNullOrEmpty( value ) ? null : value.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
}

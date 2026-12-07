using static Facepunch.Constants;

namespace Facepunch.Steps;

internal static class Build
{
	/// <param name="config">f&amp;rtbox: kept for upstream's command line; native libraries come from the dependency cache.</param>
	internal static ExitCode Run(
		BuildConfiguration config = BuildConfiguration.Developer,
		bool clean = false,
		bool skipNative = false,
		bool skipManaged = false )
	{
		foreach ( var stage in GetStages( config, clean, skipNative, skipManaged ) )
		{
			// MSBuild's hard links into the NuGet cache and between projects are the point of its stage
			var result = stage.Name == "Managed" ? stage.Run() : WritingByName( stage.Name, stage.Run );
			if ( result != ExitCode.Success )
				return ExitCode.Failure;
		}

		return ExitCode.Success;
	}

	internal static ExitCode WritingByName( string name, Func<ExitCode> run )
	{
		var game = Path.Combine( Directory.GetCurrentDirectory(), "game" );
		var before = Frtbox.GameFileLinks.Snapshot( game );
		var result = run();
		var shared = Frtbox.GameFileLinks.Shared( Frtbox.GameFileLinks.Written( before, Frtbox.GameFileLinks.Snapshot( game ) ) );
		if ( shared.Count == 0 ) return result;

		Log.Error( $"{name}: wrote {shared.Count} file(s) in game/ that share their data with other files through hard links, so the write reached those too (another project's output, the NuGet cache): put a file in place by its name (Frtbox.GameFileLinks.CopyReplacing), never through it" );
		foreach ( var (path, links) in shared.Take( 20 ) )
			Log.Error( $"  {Path.GetRelativePath( game, path )} ({links} links)" );
		return ExitCode.Failure;
	}

	internal static IEnumerable<(string Name, Func<ExitCode> Run)> GetStages(
		BuildConfiguration config = BuildConfiguration.Developer,
		bool clean = false,
		bool skipNative = false,
		bool skipManaged = false )
	{
		// Managed side only: the native side of the bindings is generated into native source we don't have.
		yield return ("Bindings", new InteropGen( skipNative: true ).Run);

		yield return ("Test fakes", BackendChecks.CheckTestFakes);

		if ( !skipNative )
			yield return ("Native", BuildNativeCode);

		if ( !skipManaged )
		{
			// Retail's managed build would precompile Breen.dll over the reviewed one, whose hash the audit pins
			yield return ("Managed", new BuildManaged( clean, BuildConfiguration.Developer ).Run);
			// Our assemblies precompiled, so a client or the editor jits about half as many methods at start
			yield return ("ReadyToRun", Frtbox.ReadyToRun.Run);
			// The editor's native side, which the editor and its tests load: a fresh checkout's check passes without a step of its own
			if ( !skipNative ) yield return ("Qt glue", InstallQtGlue);
			// The engine's shaders into the device's caches, so a client compiles none of them
			yield return ("Shaders", new BuildShaders().Run);
		}
	}

	private static ExitCode InstallQtGlue()
	{
		if ( !OperatingSystem.IsWindows() )
		{
			Log.Info( "Qt glue: not built on this platform (the editor's Linux build is unverified)" );
			return ExitCode.Success;
		}

		var root = Directory.GetCurrentDirectory();
		var install = Path.Combine( root, "game", "bin", "win64" );
		var hash = Frtbox.QtGlueInstall.InputsHash( root );
		var outcome = Frtbox.QtGlueInstall.Ensure( install, hash, Frtbox.QtGlueInstall.Store( Frtbox.QtGlueInstall.DepsRoot() ),
			() => Utility.RunProcess( "python", "-I engine/Native/qtglue/qtglue.py build", root, timeoutMs: 45 * 60 * 1000 ),
			() => Frtbox.QtGlueInstall.Installed( root, install ), Log.Info );
		switch ( outcome )
		{
			case Frtbox.QtGlueInstall.Outcome.Current: Log.Info( "Qt glue: up to date" ); break;
			case Frtbox.QtGlueInstall.Outcome.Failed: Log.Error( "Qt glue: qtglue.py build failed (see above)" ); return ExitCode.Failure;
		}
		return ExitCode.Success;
	}

	private static ExitCode BuildNativeCode()
	{
		var root = Directory.GetCurrentDirectory();
		var native = OperatingSystem.IsWindows() ? "win64" : "linuxsteamrt64";
		var stage = Path.Combine( root, "game", "bin", native );
		var python = OperatingSystem.IsWindows() ? "python" : "python3";
		var ok = Utility.RunProcess( python, $"-I engine/Tools/NativeDeps/nativedeps.py fetch slang spirvopt meshoptimizer ufbx assetlib box3d box2d lavapipe sdl3 --stage \"{stage}\"", root, timeoutMs: 30 * 60 * 1000 );
		if ( ok ) return ExitCode.Success;

		Log.Error( "Native dependencies: nativedeps.py failed (see above)" );
		return ExitCode.Failure;
	}
}

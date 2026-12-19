using System;
using System.IO;
using static Facepunch.Constants;

namespace Facepunch.Steps;

internal class BuildAddons
{
	internal ExitCode Run( bool seedOnly )
	{
		if ( !Backend.CanBuildAddons )
		{
			Log.Info( $"Skipping addon build: {Backend.NoEditorLauncher}." );
			return ExitCode.Success;
		}

		try
		{
			string rootDir = Directory.GetCurrentDirectory();
			string gameDir = Path.Combine( rootDir, "game" );

			if ( !seedOnly && !BuildSolution( gameDir ) ) return ExitCode.Failure;

			// f&rtbox: no bundled addon is built ahead (upstream's ProjectBuild --bundled): Project.BundledProjects names upstream's sandbox and benchmark addons, which aren't here
			Log.Info( seedOnly ? "f&rtbox seeds no bundled addon cache; nothing was built." : "Addons built successfully!" );
			return ExitCode.Success;
		}
		catch ( Exception ex )
		{
			Log.Error( $"Build operations failed with error: {ex}" );
			return ExitCode.Failure;
		}
	}

	static bool BuildSolution( string gameDir )
	{
		Log.Info( "Step 1: Generate solution" );

		string sboxDevPath = Path.Combine( gameDir, "frtbox-dev" + (OperatingSystem.IsWindows() ? ".exe" : "") );
		if ( !File.Exists( sboxDevPath ) )
		{
			Log.Error( $"Error: frtbox-dev not found at {sboxDevPath}" );
			return false;
		}

		// Headless; and like every f&rtbox executable a tool starts, it writes no user-level state
		bool gameTestSuccess = Utility.RunProcess(
			sboxDevPath,
			"-generatesolution",
			gameDir,
			new Dictionary<string, string> { ["FRTBOX_NO_USER_STATE"] = "1", ["FRTBOX_EDITOR_AUTOMATION"] = "1" },
			timeoutMs: 10 * 60 * 1000
		);

		if ( !gameTestSuccess )
		{
			Log.Error( "Solution generation failed!" );
			return false;
		}

		Log.Info( "Step 2: Building Addons" );

		bool addonsSuccess = Utility.RunDotnetCommand(
			gameDir,
			"build \"frtbox.slnx\""
		);

		if ( !addonsSuccess )
		{
			Log.Error( "Addons build failed!" );
			return false;
		}

		return true;
	}
}

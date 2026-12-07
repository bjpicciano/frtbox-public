using static Facepunch.Constants;

namespace Facepunch.Steps;

// Existing projects' own tooling starts s&box's executable names (an editor dock running sbox-server.exe, a check runner calling sbox-cli).
internal static class CompatibilityLaunchers
{
	const string WindowedForwarder = "Forwarder/Frtbox.Forwarder.csproj";
	const string ConsoleForwarder = "Forwarder/Frtbox.Forwarder.Console.csproj";

	static readonly (string Path, bool Windowed)[] Names =
	[
		("sbox", true),
		("sbox-dev", true),
		("sbox-launcher", true),
		("sbox-server", false),
		(Path.Combine( "bin", "managed", "sbox-cli" ), false),
	];

	public static bool Place( string rootDir, string engineDir, string runtime )
	{
		var game = Path.Combine( rootDir, "game" );

		BuildDisplay.Status( "Place compatibility launchers" );
		if ( !OperatingSystem.IsWindows() )
		{
			foreach ( var (name, _) in Names )
				WriteScript( Path.Combine( game, name ) );
			return true;
		}

		var publishRoot = Directory.CreateTempSubdirectory( "frtbox-forwarders-" ).FullName;
		try
		{
			// Published only when they changed (Frtbox.Launchers): the build keeps the last ones it published
			var launcherDir = Path.Combine( engineDir, "Launcher" );
			var kept = new Dictionary<string, string>();
			foreach ( var (project, exe) in new[] { (WindowedForwarder, "frtbox-forwarder.exe"), (ConsoleForwarder, "frtbox-forwarder-console.exe") } )
			{
				kept[project] = Frtbox.Launchers.Kept( rootDir, exe );
				var stale = Frtbox.Launchers.StaleBecause( rootDir, $"engine/Launcher/{project}", exe );
				if ( stale is null ) continue;

				Log.Info( $"Publishing {project}: {stale}" );
				BuildDisplay.Detail( $"Publish {project}" );
				var output = Path.Combine( publishRoot, Path.GetFileNameWithoutExtension( project ) );
				if ( !Utility.RunDotnetCommand( launcherDir, $"restore {project} -r {runtime} -p:Configuration=Release -p:SelfContained=false -p:RestoreRecursive=false" )
					|| !Utility.RunDotnetCommand( launcherDir, $"publish {project} -c Release -r {runtime} -p:SelfContained=false -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false --no-restore -o \"{output}\"" ) )
					return false;
				Frtbox.Launchers.Keep( rootDir, Path.Combine( output, exe ) );
			}

			foreach ( var (name, windowed) in Names )
				Frtbox.Launchers.Mirror( kept[windowed ? WindowedForwarder : ConsoleForwarder], Path.Combine( game, name + ".exe" ) );

			return true;
		}
		finally
		{
			Directory.Delete( publishRoot, true );
		}
	}

	static void WriteScript( string path )
	{
		var name = Path.GetFileName( path );
		var target = "frtbox" + name["sbox".Length..];
		File.WriteAllText( path, $"#!/bin/sh\n# f&rtbox compatibility launcher: {name} is {target}\nexec \"$(dirname \"$0\")/{target}\" \"$@\"\n" );
		if ( !OperatingSystem.IsWindows() )
			File.SetUnixFileMode( path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute );
	}
}

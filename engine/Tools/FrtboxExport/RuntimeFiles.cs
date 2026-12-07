using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Frtbox.Export;

// An apphost uses the hostfxr beside its app, and a runtime config that names the framework as included tells it the framework's files are there too.
static class RuntimeFiles
{
	static readonly string[] LauncherConfigs = ["frtbox-standalone.runtimeconfig.json", "frtbox-standalone-server.runtimeconfig.json"];

	public static JsonObject Place( string folder, bool server )
	{
		var managed = Path.Combine( folder, "bin", "managed" );
		var launcherConfig = LauncherConfigs.FirstOrDefault( c => File.Exists( Path.Combine( managed, c ) ) )
			?? throw new FileNotFoundException( $"{managed} has no {string.Join( " or ", LauncherConfigs )}: the exporter didn't write the launcher" );

		// SDL3 came with the build's native folder; a dedicated server opens no window and plays no sound, so it goes
		var nativeFolder = Path.Combine( folder, "bin", OperatingSystem.IsWindows() ? "win64" : "linuxsteamrt64" );
		var removed = new JsonArray();
		if ( server && Directory.Exists( nativeFolder ) )
		{
			foreach ( var sdl in Directory.EnumerateFiles( nativeFolder, OperatingSystem.IsWindows() ? "SDL3.dll" : "libSDL3.so*" ).ToList() )
			{
				File.Delete( sdl );
				removed.Add( Path.GetFileName( sdl ) );
				Console.WriteLine( $"runtime: no {Path.GetFileName( sdl )} on a dedicated server" );
			}
		}

		// The framework this process runs on: the newest patch of the version the engine targets
		var framework = Path.TrimEndingDirectorySeparator( RuntimeEnvironment.GetRuntimeDirectory() );
		var version = Path.GetFileName( framework );
		var dotnetRoot = Path.GetFullPath( Path.Combine( framework, "..", "..", ".." ) );
		var hostfxr = Path.Combine( dotnetRoot, "host", "fxr", version, OperatingSystem.IsWindows() ? "hostfxr.dll" : "libhostfxr.so" );
		if ( !File.Exists( hostfxr ) ) throw new FileNotFoundException( $"no hostfxr for .NET {version} at {hostfxr}" );

		int copied = 0, kept = 0;
		foreach ( var file in Directory.EnumerateFiles( framework ).Append( hostfxr ) )
		{
			if ( file.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) ) continue;
			var target = Path.Combine( managed, Path.GetFileName( file ) );
			// The engine ships some framework assemblies as packages: whichever is newer wins, as the host would pick
			if ( File.Exists( target ) && Version( target ) >= Version( file ) )
			{
				kept++;
				continue;
			}
			File.Copy( file, target, true );
			copied++;
		}

		// The notices the runtime's licence asks to travel with it, as a .NET install has them at its root
		// (an installer's ThirdPartyNotices.txt is the runtime's THIRD-PARTY-NOTICES.TXT)
		foreach ( var names in new[] { new[] { "LICENSE.txt" }, ["THIRD-PARTY-NOTICES.txt", "ThirdPartyNotices.txt"] } )
		{
			var source = Directory.EnumerateFiles( dotnetRoot ).FirstOrDefault( f => names.Contains( Path.GetFileName( f ), StringComparer.OrdinalIgnoreCase ) )
				?? throw new FileNotFoundException( $"The .NET install at {dotnetRoot} has no {names[0]}" );
			File.Copy( source, Path.Combine( managed, Path.GetFileName( source ) ), true );
		}

		var configPath = Path.Combine( managed, launcherConfig );
		var config = JsonNode.Parse( File.ReadAllText( configPath ) )!.AsObject();
		var options = config["runtimeOptions"]!.AsObject();
		options.Remove( "framework" );
		options.Remove( "frameworks" );
		options.Remove( "rollForward" );
		options["includedFrameworks"] = new JsonArray( new JsonObject { ["name"] = "Microsoft.NETCore.App", ["version"] = version } );
		File.WriteAllText( configPath, config.ToJsonString( new System.Text.Json.JsonSerializerOptions { WriteIndented = true } ) );
		Console.WriteLine( $"runtime: .NET {version}, {copied} files ({kept} the engine already had in a newer or equal version)" );

		return new JsonObject { ["removed"] = removed, ["dotnet"] = version, ["dotnetFiles"] = copied };
	}

	static System.Version Version( string file )
	{
		var info = FileVersionInfo.GetVersionInfo( file );
		return new System.Version( info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart );
	}
}

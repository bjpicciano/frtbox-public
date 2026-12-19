using System.Text.Json.Nodes;

namespace Frtbox.Export;

// The .NET runtime travels in the export's bin/dotnet, which the exporter copies whole and the launcher's apphost looks in first.
static class RuntimeFiles
{
	static readonly string[] LauncherConfigs = ["frtbox-standalone.runtimeconfig.json", "frtbox-standalone-server.runtimeconfig.json"];

	public static JsonObject Place( string folder, bool server )
	{
		var managed = Path.Combine( folder, "bin", "managed" );
		if ( !LauncherConfigs.Any( c => File.Exists( Path.Combine( managed, c ) ) ) )
			throw new FileNotFoundException( $"{managed} has no {string.Join( " or ", LauncherConfigs )}: the exporter didn't write the launcher" );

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

		return new JsonObject { ["removed"] = removed };
	}
}

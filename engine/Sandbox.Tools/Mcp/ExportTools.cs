using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Editor.Mcp;

// frtbox-cli --project <game.sbproj> --call standalone_export '{"targetDirectory": "..."}'
[McpToolset( "export", "Export the open project as a standalone game, or preview what an export ships (its content rules, runtime-content warnings and dependency costs) without saving project settings." )]
internal static class ExportTools
{
	static readonly SemaphoreSlim gate = new( 1, 1 );

	[McpTool( "standalone_export" )]
	[Description( "Export the current editor project as a standalone game into an empty or new folder, as the editor's Export Game wizard does: the game's executable (named for it, with its icon), the runtime, its compiled code and its assets imported ahead of time. Takes minutes for a large project. Returns the executable's path, the folder's size and how long the export took." )]
	public static async Task<object> Export(
		[Description( "Folder to write the game into. Must not exist or be empty." )] string targetDirectory,
		[Description( "The executable's name, without .exe. Defaults to the project's ident." )] string executableName = null,
		[Description( "Steam App ID. 0 (the default) for a game that isn't on Steam: the export then ships without the Steamworks redistributable." )] uint appId = 0,
		[Description( "An .ico file for the executable." )] string icon = null,
		[Description( "The image shown while the game starts: a PNG or JPG file, or a texture." )] string startupImage = null,
		[Description( "Ship the game's mesh files as they are, beside what was imported from them (images always ship)." )] bool includeSourceArt = false,
		[Description( "Export the game's dedicated server instead: an executable that hosts the game headless, taking the dedicated server's command line (+net_local_port, the game's convars)." )] bool dedicatedServer = false,
		[Description( "The player can pause, quit and open the settings from a pause menu on Escape (the default)." )] bool pauseMenu = true,
		[Description( "The player can open the developer console and the dev tools." )] bool developerConsole = false )
	{
		var project = Project.Current ?? throw new InvalidOperationException( "Open the project in the editor first." );
		if ( project.Config.AI?.EnableMcpCommunication == false )
			throw new InvalidOperationException( "MCP communication is disabled for this project." );
		if ( string.IsNullOrWhiteSpace( targetDirectory ) )
			throw new ArgumentException( "Give the folder to export into." );

		var target = Path.GetFullPath( targetDirectory );
		if ( Directory.Exists( target ) && Directory.EnumerateFileSystemEntries( target ).Any() )
			throw new InvalidOperationException( $"{target} isn't empty: export into a new folder." );

		if ( !await gate.WaitAsync( 0 ) )
			throw new InvalidOperationException( "An export is already running." );

		try
		{
			var config = new ExportConfig
			{
				Project = project,
				TargetDir = target,
				ExecutableName = string.IsNullOrWhiteSpace( executableName ) ? project.Package.Ident : executableName,
				AppId = appId,
				TargetIcon = icon,
				StartupImage = startupImage,
				IncludeSourceArt = includeSourceArt,
				DedicatedServer = dedicatedServer,
				PauseMenu = pauseMenu,
				DeveloperConsole = developerConsole,
			};

			var time = Stopwatch.StartNew();
			var exporter = await StandaloneExporter.FromConfig( config );
			await exporter.Run();

			var bytes = Directory.EnumerateFiles( target, "*", SearchOption.AllDirectories ).Sum( f => new FileInfo( f ).Length );
			return new
			{
				Executable = Path.Combine( target, $"{config.ExecutableName}.exe" ),
				Bytes = bytes,
				Seconds = Math.Round( time.Elapsed.TotalSeconds, 1 ),
			};
		}
		finally
		{
			gate.Release();
		}
	}
}

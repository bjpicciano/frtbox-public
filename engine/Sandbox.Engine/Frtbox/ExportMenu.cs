using Sandbox.Engine;
using System.IO;

namespace Frtbox;

// An exported game's menu host: the menu addon its exporter shipped compiled, with the choices it was exported with in that project's metadata. Upstream's exports have no menu host, so its standalone start-up skips the menu's.
internal static class ExportMenu
{
	internal const string Folder = "addons/menu";

	// The menu's stylesheets, which upstream's menu mounts from its Code folder: shipped apart from it, so the export doesn't compile an empty Code folder at start-up
	internal const string Styles = "Styles";

	internal const string PauseMenuMeta = "PauseMenu";
	internal const string DeveloperConsoleMeta = "DeveloperConsole";

	static bool pauseMenu, developerConsole;

	// A dev client and the editor's played game have both
	internal static bool PauseMenu => !Application.IsStandalone || pauseMenu;
	internal static bool DeveloperConsole => !Application.IsStandalone || developerConsole;

	internal static void Bootstrap()
	{
		if ( IMenuDll.Current is null ) return;

		// Reading the project's metadata uses Json, which the type libraries' worker is still setting up
		global::Sandbox.Engine.Bootstrap.WaitForPreparedTypeLibraries();

		var config = EngineFileSystem.Root.GetFullPath( $"{Folder}/.sbproj" );
		if ( !File.Exists( config ) ) { WithoutMenu( $"{config} is missing" ); return; }

		try
		{
			if ( Project.AddFromFile( config ) is not { } project ) { WithoutMenu( $"{config} didn't load" ); return; }
			pauseMenu = project.Config.GetMetaOrDefault( PauseMenuMeta, true );
			developerConsole = project.Config.GetMetaOrDefault( DeveloperConsoleMeta, false );

			// The menu host mounts the engine's notices from here, where an export has none (its own are in bin), so an export without the folder would fail to start
			if ( !EngineFileSystem.Root.DirectoryExists( "/thirdpartylegalnotices" ) ) EngineFileSystem.Root.CreateDirectory( "/thirdpartylegalnotices" );
			IMenuDll.Current.Bootstrap();

			// Without them the menu is unstyled, not gone
			if ( EngineFileSystem.Root.DirectoryExists( $"/{Folder}/{Styles}" ) )
				using ( GlobalContext.MenuScope() )
					FileSystem.Mounted.CreateAndMount( EngineFileSystem.Root, $"/{Folder}/{Styles}/" );
		}
		catch ( Exception e )
		{
			WithoutMenu( e.Message );
		}
	}

	// The game runs as upstream's exports do
	static void WithoutMenu( string why )
	{
		Log.Warning( $"This export runs without its menu ({why}), so it shows no overlays, settings or pause menu" );
		IMenuDll.Current = null;
		ConVarSystem.AddAssembly( typeof( ExportMenu ).Assembly, "engine", WithoutMenuContext );
	}

	// The menu's commands that the default key binds run (F1, F2 and the console key), so those keys stay quiet without it
	const string WithoutMenuContext = "export-without-menu";

	sealed class WithoutMenuAttribute : ConCmdAttribute
	{
		public WithoutMenuAttribute( string name ) : base( name, ConVarFlags.Protected ) => Context = WithoutMenuContext;
	}

	[WithoutMenu( "gameinfo" )] static void GameInfo() { }
	[WithoutMenu( "con_toggle" )] static void ConsoleToggle() { }
}

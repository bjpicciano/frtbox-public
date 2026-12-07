using Sandbox.Modals;

namespace Frtbox;

// The modal system where there is no menu host (a dedicated server, a headless run); a client, an export and the editor set the menu addon's over it. A notice carries something a developer has to see, so it goes to the log.
internal sealed class NoPlatformUi : IModalSystem
{
	public static readonly NoPlatformUi Instance = new();

#pragma warning disable CA2255 // Upstream leaves IModalSystem.Current for its menu to set, and not every process has one.
	[System.Runtime.CompilerServices.ModuleInitializer]
#pragma warning restore CA2255
	internal static void Install() => IModalSystem.Current = Instance;

	readonly HashSet<string> reported = [];

	void Unavailable( string request )
	{
		lock ( reported )
		{
			if ( !reported.Add( request ) ) return;
		}

		Log.Warning( $"{request} does nothing: f&rtbox has no platform UI. A game that wants one shows its own." );
	}

	public bool HasModalsOpen() => false;
	public bool IsModalOpen => false;
	public bool IsPauseMenuOpen => false;
	public void CloseAll( bool immediate = false ) { }

	public void Game( string packageIdent ) => Unavailable( "Game.Overlay.ShowGameModal" );
	public void Map( string map ) => Unavailable( "Game.Overlay.ShowMapModal" );
	public void Package( string packageIdent, string page ) => Unavailable( "Game.Overlay.ShowPackageModal" );
	public void Report( string packageIdent ) => Unavailable( "Game.Overlay.ShowReportModal" );
	public void PackageSelect( string query, Action<Package> onPackageSelected, Action<string> onFilterChanged = null ) => Unavailable( "Game.Overlay.ShowPackageSelector" );
	public void MapSelect( Action<string> onMapSelected, string selected = null ) => Unavailable( "Game.Overlay.ShowMapSelector" );
	public void FriendsList( in FriendsListModalOptions options ) => Unavailable( "Game.Overlay.ShowFriendsList" );
	public void Server( Sandbox.Network.LobbyInformation lobby ) => Unavailable( "The server details page" );
	public void ServerList( in ServerListConfig config ) => Unavailable( "Game.Overlay.ShowServerList" );
	public void Settings( string page = "" ) => Unavailable( "Game.Overlay.ShowSettingsModal" );
	public void CreateGame( in CreateGameOptions options ) => Unavailable( "Game.Overlay.CreateGame" );
	public void Player( SteamId steamid, string page = "" ) => Unavailable( "Game.Overlay.ShowPlayer" );
	public void News( Sandbox.Services.News newsitem ) => Unavailable( "Game.Overlay.ShowNewsModal" );
	public void PlayerList() => Unavailable( "Game.Overlay.ShowPlayerList" );
	public void WorkshopPublish( in WorkshopPublishOptions options ) => Unavailable( "Game.Overlay.WorkshopPublish" );
	public void ServiceConnector() => Unavailable( "Game.Overlay.ShowServiceConnector" );
	public void OpenUrl( string url ) => Unavailable( "Game.Overlay.OpenUrl" );
	public void PauseMenu() => Unavailable( "The pause menu" );
	public void BenchmarkResults( Guid batchId, IReadOnlyList<BenchmarkTestSummary> summaries ) => Unavailable( "Game.Overlay.ShowBenchmarkResults" );

	public void Notice( string title, string message, string icon ) => Log.Warning( $"{title}: {message}" );

	// A server that wants a password takes it from the password convar, as a matchmade join does
	public Task<string> ServerPassword( string serverName ) => Task.FromResult<string>( null );
}

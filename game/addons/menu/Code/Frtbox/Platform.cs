using MenuProject.Modals;
using MenuProject.Settings;
using Sandbox;
using Sandbox.Modals;

// Upstream's ModalSystem.cs, MenuOverlay.cs and SettingsView.razor name types of the platform menu, which isn't in the tree. These stand in for them so those files stay as upstream wrote them: each has the members they call and, but for the settings and the pause menu, shows nothing.

namespace MenuProject.Platform
{
	public class PlatformRoot
	{
		public static PlatformRoot Instance { get; set; }

		static readonly HashSet<string> reported = [];

		internal static void Unavailable( string request )
		{
			if ( reported.Add( request ) ) Log.Warning( $"{request} does nothing: f&rtbox has no platform UI. A game that wants one shows its own." );
		}

		SettingsBackdrop settings;
		PauseMenu pause;

		public bool Paused => pause.IsValid();
		public bool WantsMouse => settings.IsValid() || pause.IsValid();
		internal bool SettingsOpen => settings.IsValid();
		public string Shelf => null;
		public BaseModal ShelfModal => null;

		public void PauseForModal() { }
		public void CloseModal( BaseModal modal ) { }
		public void ShowModal( BaseModal modal ) => modal.Delete( true );
		public void ShowGame( string ident, Package package = null, string page = null ) => Unavailable( "Game.Overlay.ShowPackageModal" );
		public void ShowMap( string map ) => Unavailable( "Game.Overlay.ShowMapModal" );

		// Upstream's rules, so a game's settings button behaves as it does in s&box
		public void ToggleSettings( string category = "" )
		{
			if ( !MenuUtility.HasPauseMenu )
			{
				WithoutPauseMenu( "Game.Overlay.ShowSettingsModal" );
				return;
			}

			category = category is null or "storage" or "about" ? "" : category;

			if ( !settings.IsValid() )
			{
				settings = new SettingsBackdrop( MenuOverlay.Instance, category, CloseSettings );
			}
			else if ( category == "" )
			{
				CloseSettings();
			}
			else
			{
				settings.Page.Category = category;
				settings.Page.StateHasChanged();
			}
		}

		// The engine pauses nothing for it (multiplayer goes on), and hands the cursor to it while it is up, as for any modal
		public void Escape()
		{
			if ( settings.IsValid() ) CloseSettings();
			else if ( pause.IsValid() ) ClosePause();
			else if ( !MenuUtility.HasPauseMenu ) WithoutPauseMenu( "The pause menu" );
			else if ( PauseMenu.GameRunning && !LoadingScreen.IsVisible ) pause = MenuOverlay.Instance.AddChild( new PauseMenu { Resume = ClosePause, Settings = () => ToggleSettings(), Quit = Quit } );
		}

		void ClosePause()
		{
			pause?.Delete();
			pause = null;
		}

		void Quit()
		{
			DropSettings();
			ClosePause();

			// Ends an export and a client, and play in the editor
			Game.Close();
		}

		static void WithoutPauseMenu( string request )
		{
			if ( reported.Add( request ) ) Log.Warning( $"{request} does nothing: this game was exported without its pause menu and settings" );
		}

		void CloseSettings()
		{
			if ( !settings.IsValid() ) return;

			if ( !settings.Page.IsDirty || ModalSystem.Instance is not { } modals )
			{
				DropSettings();
				return;
			}

			modals.Open( new QuestionModal
			{
				Color = Color.Parse( "#ff5d6a" ) ?? Color.Red,
				Title = "#menu.settings.unsaved_changes",
				Message = "#menu.settings.unsaved_changes_will_be_lost",
				ConfirmText = "#menu.settings.discard_changes",
				ConfirmIcon = "delete",
				CancelText = "#menu.settings.keep_editing",
				OnConfirm = DropSettings
			} );
		}

		void DropSettings()
		{
			settings?.Page.Delete();
			settings?.Delete();
			settings = null;
		}
	}

	// Upstream's root's backdrop, in place of the platform menu the page is part of. The platform's pages and rows (storage, about, streamer mode, the benchmark package, the menu's frame rate and music) are left out: f&rtbox has neither the platform nor a main menu.
	class SettingsBackdrop : Panel
	{
		public PlatformSettings Page { get; }

		int sincePruned = -1;

		public SettingsBackdrop( Panel parent, string category, Action close )
		{
			StyleSheet.Parse( """
				.settings-backdrop
				{
					position: absolute;
					left: 0;
					top: 0;
					right: 0;
					bottom: 0;
					pointer-events: all;
					backdrop-filter: blur( 24px );
					background-color: rgba( 10, 11, 15, 0.55 );
					transition: opacity 0.3s ease-out;

					&:intro, &:outro
					{
						opacity: 0;
					}

					&:outro
					{
						pointer-events: none;
					}
				}
				""" );
			AddClass( "settings-backdrop" );
			AddEventListener( "onclick", close );

			Parent = parent;
			Page = parent.AddChild( new PlatformSettings { Category = category, OnClose = close } );

			// The view makes its catalog as it is built, so the platform's rows can only go after that: the page is unseen until they have. Not 0, which would stop the view ticking, and it would show its first build.
			Page.Style.Opacity = 0.001f;
		}

		public override void Tick()
		{
			if ( sincePruned < 0 )
			{
				if ( Page.Descendants.OfType<SettingsView>().FirstOrDefault() is not { } view ) return;

				// The developer page's rows are the developer console's
				var developer = MenuUtility.HasDeveloperConsole;
				view.Catalog.Categories.RemoveAll( x => x.Id is "storage" or "about" || (!developer && x.Id is "developer") );
				view.Catalog.Items.RemoveAll( x => x.Id is "game.streamer" or "dev.benchmark" or "display.fps_menu" or "audio.menu_music" || (!developer && x.Category is "developer") );
				view.Invalidate();
				sincePruned = 0;
				return;
			}

			// What the view's rebuild takes out fades as it goes
			if ( Page.Style.Opacity is not null && ++sincePruned > 1 && !Page.Descendants.Any( x => x.IsDeleting ) ) Page.Style.Opacity = null;
		}
	}

	public static class PlatformShelf
	{
		public static bool IsDetail( string url ) => false;
	}

	public class PackagePicker() : PlatformModal( "Game.Overlay.ShowPackageSelector" )
	{
		public string Query { get; set; }
		public Action<Package> OnPicked { get; set; }
		public Action<string> OnQueryChanged { get; set; }
	}

	public class SetupModal( string request ) : PlatformModal( request )
	{
		public static SetupModal Map( string selected, Action<string> onSelected ) => new( "Game.Overlay.ShowMapSelector" );
		public static SetupModal Game( Package package, CreateGameResults? settings = null, string map = null, Action<CreateGameResults> done = null ) => new( "Game.Overlay.CreateGame" );
	}

	public class PlayersModal() : PlatformModal( "Game.Overlay.ShowPlayerList" );

	public static class PlatformMenu
	{
		public static bool IsSwitching => false;
	}
}

namespace MenuProject.Modals
{
	// f&rtbox has no platform pages; a game that wants one brings its own
	public abstract class PlatformModal : BaseModal
	{
		protected PlatformModal( string request )
		{
			Style.Display = DisplayMode.None;
			Platform.PlatformRoot.Unavailable( request );
		}

		public override void Tick() => CloseModal( false );
	}

	public class FriendsListModal : PlatformModal
	{
		public FriendsListModal( FriendsListModalOptions _ ) : base( "Game.Overlay.ShowFriendsList" ) { }

		public Panel AnchorPanel => null;
	}

	public class ServerListModal : PlatformModal
	{
		public ServerListModal( ServerListConfig _ ) : base( "Game.Overlay.ShowServerList" ) { }
	}

	public class ServerModal() : PlatformModal( "The server details page" )
	{
		public Sandbox.Network.LobbyInformation Server { get; set; }
	}

	public class ServicesModal() : PlatformModal( "Game.Overlay.ShowServiceConnector" );

	public class PlayerModal() : PlatformModal( "Game.Overlay.ShowPlayer" )
	{
		public string Page { get; set; }
		public SteamId SteamId { get; set; }
	}

	public class PackageNewsModal() : PlatformModal( "Game.Overlay.ShowNewsModal" )
	{
		public Sandbox.Services.News News { get; set; }
	}

	public class WorkshopPublishModal() : PlatformModal( "Game.Overlay.WorkshopPublish" )
	{
		public WorkshopPublishOptions Options { get; set; }
	}

	public class BenchmarkResultModal : PlatformModal
	{
		public BenchmarkResultModal( Guid _, IReadOnlyList<BenchmarkTestSummary> __ ) : base( "Game.Overlay.ShowBenchmarkResults" ) { }
	}

	public class ReportModal() : PlatformModal( "Game.Overlay.ShowReportModal" )
	{
		public string PackageIdent { get; set; }
	}
}

namespace MenuProject.MenuUI.Popups
{
	// The platform's card for a player: what upstream's opens on a name in the chat, and on a game's Game.Overlay.ShowPlayerCard
	public class FriendCard : Panel
	{
		public static FriendCard ShowFromClick( PanelEvent e, Friend friend, Panel owner ) => null;

		public static FriendCard Show( Panel parent, Friend friend, Sandbox.UI.Popup.PositionMode position, float offset, Rect? anchor = null )
		{
			Platform.PlatformRoot.Unavailable( "Game.Overlay.ShowPlayerCard" );
			return null;
		}
	}
}

namespace MenuProject.Settings
{
	public class Storage : Panel;
	public class About : Panel;
}

namespace MenuProject
{
	public static class PackageArt
	{
		public static string Background( Package package ) => null;
	}

	// MenuOverlay makes another whenever this one is gone
	public class PartyDeck : Panel
	{
		public static PartyDeck Instance { get; private set; }

		public PartyDeck() => Instance = this;
	}
}

namespace MenuProject.Overlay.Overlays
{
	public class WorkshopDownloadOverlay : Panel;

	public class LoadingAchievements : Panel
	{
		public Package Package { get; set; }
	}
}

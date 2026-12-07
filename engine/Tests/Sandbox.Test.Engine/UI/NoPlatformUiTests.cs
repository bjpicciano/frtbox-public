using Sandbox.Diagnostics;
using Sandbox.Modals;
using System;
using System.Collections.Generic;

namespace UITests;

[TestClass]
[DoNotParallelize] // Swaps IModalSystem.Current and listens to the log
public class NoPlatformUiTests
{
	const string Unavailable = "f&rtbox has no platform UI";

	static List<string> Warnings( Action action )
	{
		var warnings = new List<string>();
		void OnLog( LogEvent entry )
		{
			if ( entry.Level == LogLevel.Warn ) lock ( warnings ) warnings.Add( entry.Message );
		}

		Logging.OnEmitted += OnLog;
		try { action(); }
		finally { Logging.OnEmitted -= OnLog; }

		return warnings;
	}

	static void WithModals( IModalSystem modals, Action action )
	{
		var previous = IModalSystem.Current;
		IModalSystem.Current = modals;
		try { action(); }
		finally { IModalSystem.Current = previous; }
	}

	static readonly (string Request, Action Call)[] Requests =
	[
		("Game.Overlay.ShowGameModal", () => Game.Overlay.ShowGameModal( "local.game" )),
		("Game.Overlay.ShowMapModal", () => Game.Overlay.ShowMapModal( "maps/a.scene" )),
		("Game.Overlay.ShowPackageModal", () => Game.Overlay.ShowPackageModal( "local.game", "reviews" )),
		("Game.Overlay.ShowReportModal", () => Game.Overlay.ShowReportModal( "local.game" )),
		("Game.Overlay.ShowPackageSelector", () => Game.Overlay.ShowPackageSelector( "type:map", _ => Assert.Fail( "nothing is chosen" ) )),
		("Game.Overlay.ShowMapSelector", () => Game.Overlay.ShowMapSelector( _ => Assert.Fail( "nothing is chosen" ) )),
		("Game.Overlay.ShowFriendsList", () => Game.Overlay.ShowFriendsList( new FriendsListModalOptions() )),
		("Game.Overlay.ShowServerList", () => Game.Overlay.ShowServerList( new ServerListConfig( "local.game" ) )),
		("Game.Overlay.ShowSettingsModal", () => Game.Overlay.ShowSettingsModal( "keybinds" )),
		("Game.Overlay.ShowServiceConnector", Game.Overlay.ShowServiceConnector),
		("Game.Overlay.CreateGame", () => Game.Overlay.CreateGame( new CreateGameOptions( null, _ => Assert.Fail( "nothing is created" ) ) )),
		("Game.Overlay.ShowPlayer", () => Game.Overlay.ShowPlayer( 76561197960279927 )),
		("Game.Overlay.ShowPlayerList", Game.Overlay.ShowPlayerList),
		("Game.Overlay.ShowNewsModal", () => Game.Overlay.ShowNewsModal( null )),
		("Game.Overlay.WorkshopPublish", () => Game.Overlay.WorkshopPublish( new WorkshopPublishOptions { Title = "x", OnComplete = _ => Assert.Fail( "nothing is published" ) } )),
		("Game.Overlay.ShowBenchmarkResults", () => Game.Overlay.ShowBenchmarkResults( Guid.NewGuid(), [] )),
		("Game.Overlay.OpenUrl", () => Game.Overlay.OpenUrl( "https://example.com/" )),
		("The pause menu", Game.Overlay.ShowPauseMenu),
	];

	[TestMethod]
	public void EveryPlatformRequestIsALoggedNoOp()
	{
		Assert.IsInstanceOfType( IModalSystem.Current, typeof( Frtbox.NoPlatformUi ) );
		var modals = new Frtbox.NoPlatformUi();

		WithModals( modals, () =>
		{
			var warnings = Warnings( () =>
			{
				foreach ( var (_, call) in Requests ) call();
				foreach ( var (_, call) in Requests ) call();
			} );

			var unavailable = warnings.Where( x => x.Contains( Unavailable ) ).ToList();
			Assert.AreEqual( Requests.Length, unavailable.Count, string.Join( "\n", warnings ) );
			foreach ( var (request, _) in Requests )
				Assert.AreEqual( 1, unavailable.Count( x => x.StartsWith( $"{request} does nothing" ) ), $"{request} should say so once:\n{string.Join( "\n", unavailable )}" );

			Assert.IsFalse( modals.IsModalOpen );
			Assert.IsFalse( modals.IsPauseMenuOpen );
			Assert.IsFalse( modals.HasModalsOpen() );
		} );
	}
}

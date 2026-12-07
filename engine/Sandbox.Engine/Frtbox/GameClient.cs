using Sandbox.Engine;
using System.Threading;

namespace Frtbox;

// f&rtbox has no platform menu: the client runs as upstream runs an exported game. The menu host a client, an export and the editor have is the developer console, the overlays a game draws on, the settings and a pause menu of ours.
internal static class GameClient
{
	internal static bool ShowsOnlyTheGame => !Application.IsEditor && !Application.IsDedicatedServer;

	// Only the backend knows whether a person can answer what is shown; without one, nobody is there
	internal static Func<bool> PersonThere { get; set; } = () => false;

	// What is loading, above the bar of the loading screen a client draws. An exported game's screen is upstream's, which has the bar alone.
	internal static void DrawLoadingStatus( int width, int height, int barY, float opacity )
	{
		if ( Application.IsStandalone ) return;

		var scale = height / 1080f;
		var title = new Rect( 0, barY - 62 * scale, width, 28 * scale );
		var subtitle = new Rect( 0, barY - 34 * scale, width, 22 * scale );
		Graphics.DrawText( title, LoadingScreen.Title ?? "", Color.White.WithAlpha( opacity ), "Poppins", 15 * scale, 600 );
		Graphics.DrawText( subtitle, LoadingScreen.Subtitle ?? "", new Color( 0.6f, 0.64f, 0.71f ).WithAlpha( opacity ), "Poppins", 12 * scale, 500 );
	}

	static int launches;

	internal static bool IsLaunching => Volatile.Read( ref launches ) > 0;

	internal static IDisposable Launching()
	{
		Interlocked.Increment( ref launches );
		return new Launch();
	}

	sealed class Launch : IDisposable
	{
		int disposed;

		public void Dispose()
		{
			if ( Interlocked.Exchange( ref disposed, 1 ) == 0 ) Interlocked.Decrement( ref launches );
		}
	}
}

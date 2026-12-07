namespace Frtbox;

// Upstream left its wait on pending resource work commented out ("some people are locking up forever"); every import ends, and this gives up after a few minutes all the same.
internal static class PendingResources
{
	static readonly TimeSpan Limit = TimeSpan.FromMinutes( 5 );

	public static async Task WaitAsync( Func<bool> stale )
	{
		if ( !NativeEngine.g_pResourceSystem.HasPendingWork() ) return;
		var clock = System.Diagnostics.Stopwatch.StartNew();
		LoadingScreen.Subtitle = "Loading Resources..";
		while ( NativeEngine.g_pResourceSystem.HasPendingWork() && !stale() )
		{
			if ( clock.Elapsed > Limit )
			{
				Log.Warning( $"resources still loading after {Limit.TotalMinutes:0} minutes; the scene's load ends without them" );
				return;
			}
			await GameTask.DelayRealtime( 5 );
		}
	}
}

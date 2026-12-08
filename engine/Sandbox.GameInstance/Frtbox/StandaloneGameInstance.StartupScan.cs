namespace Sandbox;

internal partial class StandaloneGameInstance
{
	// Start-up's resource scan (Bootstrap.BeginResourceScan) is the menu's to take. An export whose menu didn't load leaves it here, and it mustn't still be walking the files as the game mounts and scans again
	async Task StartupScanDone()
	{
		if ( Sandbox.Engine.Bootstrap.TakeResourceScan() is not { } scan ) return;
		try { await scan; }
		catch ( System.Exception e ) { Log.Warning( e, "Resource scan failed" ); }
	}
}

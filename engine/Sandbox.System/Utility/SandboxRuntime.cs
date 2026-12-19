using Sandbox.Diagnostics;
using System.Threading;

namespace Sandbox.Internal;

/// <summary>
/// The .NET runtime's sandbox hooks: our runtime build treats code from a sandboxed load context as untrusted and keeps
/// a pool of its own for it. They're private runtime members reached through UnsafeAccessor, so a stock runtime lacks them;
/// game code loads on one all the same, unsandboxed.
/// </summary>
internal static class SandboxRuntime
{
	static readonly Logger log = new( "SandboxRuntime" );
	static int missingReported;

	/// <summary>
	/// Logs, once per process, that the runtime has no sandbox hooks. True for the call that logged it.
	/// </summary>
	internal static bool ReportMissingHook()
	{
		if ( Interlocked.Exchange( ref missingReported, 1 ) != 0 )
			return false;

		log.Info( $"The .NET runtime in {System.IO.Path.GetDirectoryName( typeof( object ).Assembly.Location )} has no sandbox hooks: game code isn't sandboxed" ); // f&rtbox: ours is the stock runtime, which README says, and an export runs only the code it shipped with
		return true;
	}

	/// <summary>Forgets the report, so a test can see the next one.</summary>
	internal static void ResetReportForTests() => Interlocked.Exchange( ref missingReported, 0 );
}

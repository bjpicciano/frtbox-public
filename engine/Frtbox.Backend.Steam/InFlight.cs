using System;
using System.Diagnostics;
using System.Threading;

namespace Frtbox.Backend.Steam;

// Shutdown zeroes the interface pointers first, then waits for the open scopes before SteamAPI_Shutdown unloads them.
internal static class InFlight
{
	static int count;

	public static int Count => Volatile.Read( ref count );

	public static Scope Begin()
	{
		Interlocked.Increment( ref count );
		return default;
	}

	public readonly struct Scope : IDisposable
	{
		public void Dispose() => Interlocked.Decrement( ref count );
	}

	public static bool Drain( TimeSpan timeout )
	{
		// Orders the caller's pointer writes before the count read, against Begin's increment before its pointer read
		Interlocked.MemoryBarrier();

		var clock = Stopwatch.StartNew();
		var spin = new SpinWait();
		while ( Count > 0 )
		{
			if ( clock.Elapsed > timeout ) return false;
			spin.SpinOnce();
		}

		return true;
	}
}

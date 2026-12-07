using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

// Only for hosts without the SDL module (the headless dedicated server); the last fraction of a millisecond is spun, as SDL does.
[Provider( -1 )]
internal sealed partial class FrameSleep : ISdlStatic
{
	[ThreadStatic] static IntPtr timer;

	void ISdlStatic.DelayPrecise( ulong ns )
	{
		var deadline = Stopwatch.GetTimestamp() + (long)(ns * (double)Stopwatch.Frequency / 1e9);
		while ( true )
		{
			var left = deadline - Stopwatch.GetTimestamp();
			if ( left <= 0 ) return;

			var leftNs = left * 1e9 / Stopwatch.Frequency;
			if ( leftNs < 500_000 ) Thread.SpinWait( 32 );
			else Sleep( (long)(leftNs - 250_000) );
		}
	}

	static void Sleep( long ns )
	{
		if ( OperatingSystem.IsWindows() )
		{
			if ( timer == IntPtr.Zero ) timer = CreateWaitableTimerExW( IntPtr.Zero, null, HighResolution, TimerAllAccess );
			var due = -(ns / 100); // relative, in 100 ns units
			if ( timer != IntPtr.Zero && SetWaitableTimer( timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false ) )
			{
				WaitForSingleObject( timer, uint.MaxValue );
				return;
			}
		}

		Thread.Sleep( TimeSpan.FromTicks( Math.Max( 1, ns / 100 ) ) );
	}

	const uint HighResolution = 0x2, TimerAllAccess = 0x1F0003;

	[LibraryImport( "kernel32.dll", StringMarshalling = StringMarshalling.Utf16 )]
	private static partial IntPtr CreateWaitableTimerExW( IntPtr attributes, string name, uint flags, uint access );

	[LibraryImport( "kernel32.dll" )]
	[return: MarshalAs( UnmanagedType.Bool )]
	private static partial bool SetWaitableTimer( IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr argument, [MarshalAs( UnmanagedType.Bool )] bool resume );

	[LibraryImport( "kernel32.dll" )]
	private static partial uint WaitForSingleObject( IntPtr handle, uint milliseconds );
}

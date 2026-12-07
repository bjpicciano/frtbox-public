using System;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Core;

// Runtime events (EventListener's OSThreadId) report the OS thread id; .NET only exposes the managed one.
internal static partial class OsThread
{
	[ThreadStatic] static ulong id;

	public static ulong CurrentId => id != 0 ? id : id = Query();

	static ulong Query()
	{
		try
		{
			if ( OperatingSystem.IsWindows() ) return GetCurrentThreadId();
			if ( OperatingSystem.IsLinux() ) return (ulong)gettid();
			if ( OperatingSystem.IsMacOS() && pthread_threadid_np( IntPtr.Zero, out var tid ) == 0 ) return tid;
		}
		catch ( Exception )
		{
		}

		return (ulong)Environment.CurrentManagedThreadId;
	}

	[LibraryImport( "kernel32" )]
	private static partial uint GetCurrentThreadId();

	[LibraryImport( "libc" )]
	private static partial int gettid();

	[LibraryImport( "libc" )]
	private static partial int pthread_threadid_np( IntPtr thread, out ulong id );
}

using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Frtbox.Test.Client;

// The owner works at this desktop while tests run: no window a client starts may take focus. Foreground changes are hooked for the whole run, so even a moment's activation between two looks counts.
[TestClass]
public class FocusTests
{
	[TestMethod, TestCategory( "HardRule" ), Timeout( 240_000 )]
	public void ClientNeverTakesTheForegroundNorShowsAnActivatableWindow()
	{
		if ( !OperatingSystem.IsWindows() ) Assert.Inconclusive( $"{HardRuleSkip.NotWindows}: Windows' foreground and activation rules" );

		var tree = new ConcurrentDictionary<int, bool>();
		var problems = new ConcurrentDictionary<string, bool>();
		var seen = new ConcurrentDictionary<IntPtr, string>();
		using var foreground = new ForegroundWatch();

		using var client = Client.Run( "game.minimal", 30, TimeSpan.FromSeconds( 180 ), process =>
		{
			foreach ( var pid in Descendants( process.Id ) ) tree[pid] = true;
			EnumWindows( ( window, _ ) =>
			{
				GetWindowThreadProcessId( window, out var pid );
				if ( !tree.ContainsKey( (int)pid ) || !IsWindowVisible( window ) ) return true;

				var name = $"{ClassName( window )} (process {pid})";
				seen[window] = name;
				var style = GetWindowLongPtrW( window, ExStyle ).ToInt64();
				if ( (style & NoActivate) == 0 && IsWindowEnabled( window ) ) problems[$"{name} is activatable (no WS_EX_NOACTIVATE)"] = true;
				if ( GetWindowRect( window, out var rect ) && MonitorFromRect( ref rect, 0 ) != IntPtr.Zero )
					problems[$"{name} is on a monitor at {rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top}"] = true;
				return true;
			}, IntPtr.Zero );
		} );

		foreach ( var (window, pid) in foreground.Changes )
		{
			if ( tree.ContainsKey( pid ) ) problems[$"{ClassName( window )} (process {pid}) became the foreground window"] = true;
		}

		Console.WriteLine( $"Windows judged: {string.Join( "; ", seen.Values.Distinct() )}; foreground changes: {foreground.Changes.Count()}" );
		if ( seen.IsEmpty && problems.IsEmpty ) Assert.Inconclusive( $"The client showed no window to judge:\n{client.Output}" );
		Assert.IsTrue( problems.IsEmpty, string.Join( "\n", problems.Keys.Order() ) + $"\n\nWindows seen: {string.Join( "; ", seen.Values.Distinct() )}" );
	}

	static List<int> Descendants( int root )
	{
		var parents = new List<(int Pid, int Parent)>();
		var snapshot = CreateToolhelp32Snapshot( 0x2, 0 );
		if ( snapshot == IntPtr.Zero || snapshot == new IntPtr( -1 ) ) return [root];
		try
		{
			var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
			for ( var more = Process32FirstW( snapshot, ref entry ); more; more = Process32NextW( snapshot, ref entry ) )
				parents.Add( ((int)entry.ProcessId, (int)entry.ParentProcessId) );
		}
		finally { CloseHandle( snapshot ); }

		var found = new List<int> { root };
		for ( int i = 0; i < found.Count; i++ )
			found.AddRange( parents.Where( x => x.Parent == found[i] && x.Pid != found[i] && !found.Contains( x.Pid ) ).Select( x => x.Pid ) );
		return found;
	}

	static string ClassName( IntPtr window )
	{
		var name = new char[256];
		var length = GetClassNameW( window, name, name.Length );
		return length > 0 ? new string( name, 0, length ) : $"window {window}";
	}

	sealed class ForegroundWatch : IDisposable
	{
		readonly ConcurrentQueue<(IntPtr, int)> changes = new();
		readonly Thread thread;
		volatile bool stop;
		WinEventProc callback;

		public IEnumerable<(IntPtr Window, int Pid)> Changes => changes;

		public ForegroundWatch()
		{
			using var ready = new ManualResetEventSlim();
			thread = new Thread( () =>
			{
				callback = ( _, _, window, _, _, _, _ ) =>
				{
					GetWindowThreadProcessId( window, out var pid );
					changes.Enqueue( (window, (int)pid) );
				};
				// Out of context: the callback runs on this thread, from its message queue
				var hook = SetWinEventHook( 0x0003, 0x0003, IntPtr.Zero, callback, 0, 0, 0 );
				ready.Set();
				while ( !stop )
				{
					while ( PeekMessageW( out var message, IntPtr.Zero, 0, 0, 1 ) ) DispatchMessageW( ref message );
					Thread.Sleep( 20 );
				}
				if ( hook != IntPtr.Zero ) UnhookWinEvent( hook );
			} )
			{ IsBackground = true, Name = "foreground watch" };
			thread.Start();
			ready.Wait();
		}

		public void Dispose()
		{
			stop = true;
			thread.Join( 5000 );
		}
	}

	const int ExStyle = -20;
	const long NoActivate = 0x08000000;

	delegate bool EnumWindowsProc( IntPtr window, IntPtr parameter );

	delegate void WinEventProc( IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time );

	[StructLayout( LayoutKind.Sequential )]
	struct Rect
	{
		public int Left, Top, Right, Bottom;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct Message
	{
		public IntPtr Window;
		public uint Id;
		public IntPtr WParam, LParam;
		public uint Time;
		public int X, Y;
		public uint Private;
	}

	[StructLayout( LayoutKind.Sequential, CharSet = CharSet.Unicode )]
	struct ProcessEntry
	{
		public int Size;
		public uint Usage, ProcessId;
		public IntPtr DefaultHeapId;
		public uint ModuleId, Threads, ParentProcessId;
		public int PriorityClassBase;
		public uint Flags;
		[MarshalAs( UnmanagedType.ByValTStr, SizeConst = 260 )] public string ExeFile;
	}

	[DllImport( "user32.dll" )] static extern bool EnumWindows( EnumWindowsProc callback, IntPtr parameter );
	[DllImport( "user32.dll" )] static extern uint GetWindowThreadProcessId( IntPtr window, out uint pid );
	[DllImport( "user32.dll" )] static extern bool IsWindowVisible( IntPtr window );
	[DllImport( "user32.dll" )] static extern bool IsWindowEnabled( IntPtr window );
	[DllImport( "user32.dll" )] static extern IntPtr GetWindowLongPtrW( IntPtr window, int index );
	[DllImport( "user32.dll" )] static extern bool GetWindowRect( IntPtr window, out Rect rect );
	[DllImport( "user32.dll" )] static extern IntPtr MonitorFromRect( ref Rect rect, uint flags );
	[DllImport( "user32.dll", CharSet = CharSet.Unicode )] static extern int GetClassNameW( IntPtr window, char[] name, int length );
	[DllImport( "user32.dll" )] static extern IntPtr SetWinEventHook( uint min, uint max, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags );
	[DllImport( "user32.dll" )] static extern bool UnhookWinEvent( IntPtr hook );
	[DllImport( "user32.dll" )] static extern bool PeekMessageW( out Message message, IntPtr window, uint min, uint max, uint remove );
	[DllImport( "user32.dll" )] static extern IntPtr DispatchMessageW( ref Message message );
	[DllImport( "kernel32.dll" )] static extern IntPtr CreateToolhelp32Snapshot( uint flags, uint pid );
	[DllImport( "kernel32.dll", CharSet = CharSet.Unicode )] static extern bool Process32FirstW( IntPtr snapshot, ref ProcessEntry entry );
	[DllImport( "kernel32.dll", CharSet = CharSet.Unicode )] static extern bool Process32NextW( IntPtr snapshot, ref ProcessEntry entry );
	[DllImport( "kernel32.dll" )] static extern bool CloseHandle( IntPtr handle );
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace Frtbox;

// A tool that started sbox-dev.exe holds the pid of the forwarder (engine/Launcher/Forwarder), not of the f&rtbox process behind it that serves the MCP pipe.
internal static class ForwardedProcess
{
	const string Description = "f&rtbox compatibility launcher";

	public static Process Resolve( Process process )
	{
		if ( !OperatingSystem.IsWindows() || !IsForwarder( process ) )
			return process;

		foreach ( var id in Children( process.Id ) )
		{
			try
			{
				var child = Process.GetProcessById( id );
				// A child started after its parent: a recycled parent id never makes an older process look like one
				if ( child.ProcessName.StartsWith( "frtbox", StringComparison.OrdinalIgnoreCase ) && child.StartTime >= process.StartTime )
					return child;
			}
			catch ( Exception e ) when ( e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception )
			{
			}
		}

		return process;
	}

	static bool IsForwarder( Process process )
	{
		try
		{
			var path = process.MainModule?.FileName;
			if ( path is null )
				return false;

			var version = FileVersionInfo.GetVersionInfo( path );
			return version.ProductName == "f&rtbox" && version.FileDescription == Description;
		}
		catch ( Exception e ) when ( e is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException )
		{
			return false;
		}
	}

	static IEnumerable<int> Children( int parent )
	{
		var snapshot = CreateToolhelp32Snapshot( SnapProcess, 0 );
		if ( snapshot == IntPtr.Zero || snapshot == new IntPtr( -1 ) )
			yield break;

		try
		{
			var entry = new ProcessEntry { dwSize = Marshal.SizeOf<ProcessEntry>() };
			var found = new List<int>();
			for ( var more = Process32FirstW( snapshot, ref entry ); more; more = Process32NextW( snapshot, ref entry ) )
				if ( entry.th32ParentProcessID == parent )
					found.Add( entry.th32ProcessID );

			foreach ( var id in found.OrderBy( x => x ) )
				yield return id;
		}
		finally
		{
			CloseHandle( snapshot );
		}
	}

	const uint SnapProcess = 0x2;

	[StructLayout( LayoutKind.Sequential, CharSet = CharSet.Unicode )]
	struct ProcessEntry
	{
		public int dwSize;
		public int cntUsage;
		public int th32ProcessID;
		public IntPtr th32DefaultHeapID;
		public int th32ModuleID;
		public int cntThreads;
		public int th32ParentProcessID;
		public int pcPriClassBase;
		public int dwFlags;
		[MarshalAs( UnmanagedType.ByValTStr, SizeConst = 260 )]
		public string szExeFile;
	}

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern IntPtr CreateToolhelp32Snapshot( uint flags, uint processId );

	[DllImport( "kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern bool Process32FirstW( IntPtr snapshot, ref ProcessEntry entry );

	[DllImport( "kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern bool Process32NextW( IntPtr snapshot, ref ProcessEntry entry );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern bool CloseHandle( IntPtr handle );
}

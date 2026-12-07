using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

// The machine's counts, not this process's: a process held to a CPU share by a job object sees fewer in Environment.ProcessorCount.
internal static partial class MachineInfo
{
	public static void Report()
	{
		var (name, hz) = Processor();
		ManagedCall.SystemInfo.Set( name, (ushort)Math.Clamp( LogicalProcessors(), 1, ushort.MaxValue ), hz, PhysicalMemory() );
	}

	static (string Name, ulong Hz) Processor()
	{
		try
		{
			if ( OperatingSystem.IsWindows() )
			{
				using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey( @"HARDWARE\DESCRIPTION\System\CentralProcessor\0" );
				var name = (key?.GetValue( "ProcessorNameString" ) as string)?.Trim();
				var mhz = key?.GetValue( "~MHz" ) is int value ? (ulong)value : 0;
				return (name ?? "unknown", mhz * 1_000_000);
			}

			if ( OperatingSystem.IsLinux() && File.Exists( "/proc/cpuinfo" ) )
			{
				var lines = File.ReadAllLines( "/proc/cpuinfo" );
				var name = Field( lines, "model name" );
				var mhz = double.TryParse( Field( lines, "cpu MHz" ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m ) ? m : 0;
				return (name ?? "unknown", (ulong)(mhz * 1_000_000));
			}
		}
		catch ( Exception ) { }

		return ("unknown", 0);
	}

	static string Field( string[] lines, string name ) =>
		lines.FirstOrDefault( l => l.StartsWith( name, StringComparison.Ordinal ) && l.Contains( ':' ) )?.Split( ':', 2 )[1].Trim();

	static int LogicalProcessors()
	{
		if ( OperatingSystem.IsWindows() )
		{
			var all = GetActiveProcessorCount( 0xFFFF );
			if ( all > 0 ) return (int)all;
		}

		if ( OperatingSystem.IsLinux() && File.Exists( "/proc/cpuinfo" ) )
		{
			try
			{
				var count = File.ReadLines( "/proc/cpuinfo" ).Count( l => l.StartsWith( "processor", StringComparison.Ordinal ) );
				if ( count > 0 ) return count;
			}
			catch ( IOException ) { }
		}

		return Environment.ProcessorCount;
	}

	static ulong PhysicalMemory()
	{
		if ( OperatingSystem.IsWindows() )
		{
			var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
			if ( GlobalMemoryStatusEx( ref status ) ) return status.TotalPhys;
		}

		if ( OperatingSystem.IsLinux() && File.Exists( "/proc/meminfo" ) )
		{
			try
			{
				var total = File.ReadLines( "/proc/meminfo" ).FirstOrDefault( l => l.StartsWith( "MemTotal:", StringComparison.Ordinal ) );
				var kb = total?.Split( ' ', StringSplitOptions.RemoveEmptyEntries ).ElementAtOrDefault( 1 );
				if ( ulong.TryParse( kb, out var value ) ) return value * 1024;
			}
			catch ( IOException ) { }
		}

		return (ulong)Math.Max( 0, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes );
	}

	[StructLayout( LayoutKind.Sequential )]
	struct MemoryStatusEx
	{
		public uint Length;
		public uint MemoryLoad;
		public ulong TotalPhys;
		public ulong AvailPhys;
		public ulong TotalPageFile;
		public ulong AvailPageFile;
		public ulong TotalVirtual;
		public ulong AvailVirtual;
		public ulong AvailExtendedVirtual;
	}

	[LibraryImport( "kernel32.dll", SetLastError = true )]
	[return: MarshalAs( UnmanagedType.Bool )]
	private static partial bool GlobalMemoryStatusEx( ref MemoryStatusEx buffer );

	[LibraryImport( "kernel32.dll" )]
	private static partial uint GetActiveProcessorCount( ushort groupNumber );
}

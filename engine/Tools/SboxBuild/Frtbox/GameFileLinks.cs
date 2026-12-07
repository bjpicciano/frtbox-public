using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Facepunch.Frtbox;

// The build hard-links its outputs, so a file in game/ can share its data with the NuGet cache: a stage replaces a file by its name, never writes through it. Self-contained: Sandbox.Test.Unit compiles it in.
internal static class GameFileLinks
{
	public static Dictionary<string, (DateTime Modified, long Length)> Snapshot( string folder )
	{
		var files = new Dictionary<string, (DateTime, long)>( StringComparer.OrdinalIgnoreCase );
		if ( !Directory.Exists( folder ) ) return files;
		var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
		foreach ( var file in new DirectoryInfo( folder ).EnumerateFiles( "*", options ) )
			files[file.FullName] = (file.LastWriteTimeUtc, file.Length);
		return files;
	}

	public static List<string> Written( Dictionary<string, (DateTime Modified, long Length)> before, Dictionary<string, (DateTime Modified, long Length)> after ) =>
		after.Where( x => !before.TryGetValue( x.Key, out var was ) || was != x.Value ).Select( x => x.Key ).Order( StringComparer.OrdinalIgnoreCase ).ToList();

	public static List<(string Path, int Links)> Shared( IEnumerable<string> files ) =>
		files.Select( f => (Path: f, Links: Links( f )) ).Where( x => x.Links > 1 ).ToList();

	public static int Links( string path )
	{
		if ( OperatingSystem.IsWindows() )
		{
			// No access asked, only attributes: a file a running process holds open is still read
			using var handle = CreateFileW( path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics, IntPtr.Zero );
			return !handle.IsInvalid && GetFileInformationByHandle( handle, out var info ) ? (int)info.NumberOfLinks : 1;
		}

		try
		{
			var stat = new ProcessStartInfo( "stat", ["-c", "%h", "--", path] ) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
			using var process = Process.Start( stat )!;
			var output = process.StandardOutput.ReadToEnd();
			process.WaitForExit( 10_000 );
			return int.TryParse( output.Trim(), out var links ) ? links : 1;
		}
		catch ( Exception e ) when ( e is System.ComponentModel.Win32Exception or InvalidOperationException )
		{
			return 1;
		}
	}

	public static void CopyReplacing( string source, string target )
	{
		var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
		try
		{
			File.Copy( source, temporary );
			File.Move( temporary, target, true );
		}
		finally
		{
			if ( File.Exists( temporary ) ) File.Delete( temporary );
		}
	}

	const uint BackupSemantics = 0x02000000;

	[StructLayout( LayoutKind.Sequential, Pack = 4 )]
	struct ByHandleFileInformation
	{
		public uint FileAttributes;
		public long CreationTime, LastAccessTime, LastWriteTime;
		public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
	}

	[DllImport( "kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern SafeFileHandle CreateFileW( string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template );

	[DllImport( "kernel32.dll", SetLastError = true )]
	static extern bool GetFileInformationByHandle( SafeFileHandle file, out ByHandleFileInformation information );
}

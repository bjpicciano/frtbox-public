#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

// A file a test adds to its core is seen only by the processes started from it, never by the checkout's other processes. Writes into a linked file or folder are the checkout's.
public sealed class PrivateGameFolder : IDisposable
{
	readonly string root;
	readonly List<string> junctions = [];

	public string Path { get; }

	PrivateGameFolder( string root )
	{
		this.root = root;
		Path = System.IO.Path.Combine( root, "game" );
	}

	public static PrivateGameFolder Of( string game )
	{
		if ( !OperatingSystem.IsWindows() ) throw new AssertInconclusiveException( "A private game folder is made of junctions and hard links, which are Windows'" );

		game = System.IO.Path.GetFullPath( game );
		var mirror = new PrivateGameFolder( Directory.CreateTempSubdirectory( "frtbox-game-" ).FullName );
		try
		{
			Directory.CreateDirectory( mirror.Path );
			foreach ( var entry in new DirectoryInfo( game ).EnumerateFileSystemInfos() )
			{
				var target = System.IO.Path.Combine( mirror.Path, entry.Name );
				if ( entry is FileInfo ) Link( target, entry.FullName );
				else if ( entry.Name.Equals( "core", StringComparison.OrdinalIgnoreCase ) ) LinkTree( target, entry.FullName );
				else mirror.Junction( target, entry.FullName );
			}

			return mirror;
		}
		catch
		{
			mirror.Dispose();
			throw;
		}
	}

	static void LinkTree( string target, string source )
	{
		Directory.CreateDirectory( target );

		// Never a compiled file: one in core is another test's decoy, which a link would let this test's processes open as the same file
		foreach ( var file in Directory.EnumerateFiles( source ) )
		{
			if ( !file.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) Link( System.IO.Path.Combine( target, System.IO.Path.GetFileName( file ) ), file );
		}

		foreach ( var folder in Directory.EnumerateDirectories( source ) ) LinkTree( System.IO.Path.Combine( target, System.IO.Path.GetFileName( folder ) ), folder );
	}

	static void Link( string link, string existing )
	{
		// A hard link needs the same volume; a copy (a file on another one) is the fallback
		if ( !CreateHardLinkW( link, existing, IntPtr.Zero ) ) File.Copy( existing, link );
	}

	// A junction needs no privilege, unlike a symbolic link.
	void Junction( string link, string target )
	{
		Directory.CreateDirectory( link );
		junctions.Add( link );

		var substitute = System.Text.Encoding.Unicode.GetBytes( @"\??\" + target );
		var print = System.Text.Encoding.Unicode.GetBytes( target );
		using var data = new MemoryStream();
		using var writer = new BinaryWriter( data );
		var pathBuffer = substitute.Length + 2 + print.Length + 2;
		writer.Write( MountPointTag );
		writer.Write( (ushort)(8 + pathBuffer) );
		writer.Write( (ushort)0 );
		writer.Write( (ushort)0 ); // substitute name offset
		writer.Write( (ushort)substitute.Length );
		writer.Write( (ushort)(substitute.Length + 2) ); // print name offset
		writer.Write( (ushort)print.Length );
		writer.Write( substitute );
		writer.Write( (ushort)0 );
		writer.Write( print );
		writer.Write( (ushort)0 );
		var buffer = data.ToArray();

		using var handle = CreateFileW( link, GenericWrite, 0, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero );
		if ( handle.IsInvalid ) throw new IOException( $"Couldn't open {link} to make it a junction ({Marshal.GetLastPInvokeError()})" );
		if ( !DeviceIoControl( handle, SetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero ) )
			throw new IOException( $"Couldn't make {link} a junction to {target} ({Marshal.GetLastPInvokeError()})" );
	}

	public void Dispose()
	{
		// The junctions first, as links (removing a junction's folder removes the junction, not what it points at), so nothing below can reach the checkout
		foreach ( var junction in junctions )
		{
			try { Directory.Delete( junction, false ); }
			catch ( IOException ) { }
			catch ( UnauthorizedAccessException ) { }
		}

		foreach ( var junction in junctions )
		{
			if ( Directory.Exists( junction ) && new DirectoryInfo( junction ).LinkTarget is not null ) return; // left in place rather than risk following it
		}

		try { Directory.Delete( root, true ); }
		catch ( IOException ) { }
		catch ( UnauthorizedAccessException ) { }
	}

	const uint MountPointTag = 0xA0000003;
	const uint GenericWrite = 0x40000000;
	const uint OpenExisting = 3;
	const uint BackupSemantics = 0x02000000;
	const uint OpenReparsePoint = 0x00200000;
	const uint SetReparsePoint = 0x000900A4; // FSCTL_SET_REPARSE_POINT

	[DllImport( "kernel32", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern bool CreateHardLinkW( string link, string existing, IntPtr security );

	[DllImport( "kernel32", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern SafeFileHandle CreateFileW( string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template );

	[DllImport( "kernel32", SetLastError = true )]
	static extern bool DeviceIoControl( SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped );
}

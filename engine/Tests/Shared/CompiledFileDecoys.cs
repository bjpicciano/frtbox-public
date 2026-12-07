#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

// An exclusive oplock is broken by an open that reads or writes data, not by an existence probe. Put the core decoys in a PrivateGameFolder, so only the process under test sees them.
public sealed class CompiledFileDecoys : IDisposable
{
	static readonly string[] Kinds = [".vmdl", ".vmat", ".vtex", ".vsnd", ".sound", ".prefab", ".scene", ".vpcf", ".vanmgrph", ".vmap", ".sndscape", ".surface"];

	static readonly Regex NamePattern = new( @"[""']([\w\-. /]+\.(?:vmdl|vmat|vtex|vsnd|sound|prefab|vpcf|vanmgrph|png|tga|jpg|psd|fbx|obj))[""']", RegexOptions.IgnoreCase );

	readonly List<string> created = [];
	readonly List<SafeFileHandle> handles = [];
	readonly ConcurrentDictionary<string, bool> opened = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, uint> broken = new( StringComparer.OrdinalIgnoreCase );
	volatile bool disposing;

	public IReadOnlyList<string> Watched => created;

	public IReadOnlyList<string> Opened => opened.Keys.Order().ToList();

	public static CompiledFileDecoys Around( string project, string game )
	{
		if ( !OperatingSystem.IsWindows() ) throw new AssertInconclusiveException( "Decoys are watched with Windows oplocks" );

		var decoys = new CompiledFileDecoys();
		try
		{
			var assets = Path.Combine( project, "Assets" );
			var core = Path.Combine( game, "core" );
			var sources = Directory.EnumerateFiles( assets, "*", SearchOption.AllDirectories ).ToList();
			sources.AddRange( Named( sources, [assets, core] ).Where( x => x.StartsWith( core, StringComparison.OrdinalIgnoreCase ) ) );
			foreach ( var source in sources.Distinct( StringComparer.OrdinalIgnoreCase ) )
			{
				var compiled = source + "_c";
				if ( !Kinds.Contains( Path.GetExtension( source ), StringComparer.OrdinalIgnoreCase ) || File.Exists( compiled ) ) continue;
				var garbage = new byte[256];
				Random.Shared.NextBytes( garbage );
				File.WriteAllBytes( compiled, garbage );
				decoys.created.Add( compiled );
			}

			// Whatever opens new files by itself (a virus scanner) does so in the first moments: those it reached are watched again
			Thread.Sleep( 2000 );
			IEnumerable<string> pending = decoys.created;
			for ( int round = 0; round < 4; round++ )
			{
				foreach ( var path in pending.ToList() ) decoys.Watch( path );
				Thread.Sleep( 3000 );
				if ( !decoys.broken.IsEmpty ) Assert.Inconclusive( $"Oplocks ended with an error, so the decoys can't be watched: {string.Join( ", ", decoys.broken )}" );
				if ( decoys.opened.IsEmpty ) return decoys;
				pending = decoys.Opened;
				decoys.opened.Clear();
			}

			Assert.Inconclusive( $"Something on this machine keeps opening new files, so the decoys can't be watched: {string.Join( ", ", pending )}" );
			return decoys;
		}
		catch
		{
			decoys.Dispose();
			throw;
		}
	}

	static List<string> Named( IEnumerable<string> sources, string[] roots )
	{
		var found = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var pending = new Queue<string>( sources );
		while ( pending.TryDequeue( out var file ) )
		{
			if ( !Kinds.Contains( Path.GetExtension( file ), StringComparer.OrdinalIgnoreCase ) || !File.Exists( file ) ) continue;
			foreach ( Match match in NamePattern.Matches( File.ReadAllText( file ) ) )
			{
				var relative = match.Groups[1].Value.Replace( '\\', '/' ).TrimStart( '/' );
				var full = roots.Select( root => Path.GetFullPath( Path.Combine( root, relative ) ) ).FirstOrDefault( File.Exists );
				if ( full is not null && found.Add( full ) ) pending.Enqueue( full );
			}
		}

		return found.ToList();
	}

	[System.Runtime.Versioning.SupportedOSPlatform( "windows" )]
	void Watch( string path )
	{
		// Not granted while another process still has the file open
		for ( int attempt = 0; attempt < 50; attempt++, Thread.Sleep( 100 ) )
			if ( TryWatch( path ) is 0 ) return;
		Assert.Inconclusive( $"No oplock on {path} (error {TryWatch( path )}): its file system can't watch it" );
	}

	[System.Runtime.Versioning.SupportedOSPlatform( "windows" )]
	unsafe int TryWatch( string path )
	{
		var handle = CreateFileW( path, GenericRead, ShareAll, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero );
		if ( handle.IsInvalid ) throw new IOException( $"Couldn't open {path} to watch it ({Marshal.GetLastPInvokeError()})" );
		lock ( handles ) handles.Add( handle );

		// REQUEST_OPLOCK_INPUT_BUFFER (version 1: a Read-Write oplock, requested) and room for its output
		byte[] buffer = [1, 0, InputSize, 0, CacheRead | CacheWrite, 0, 0, 0, 1, 0, 0, 0, .. new byte[24]];
		var pinned = GCHandle.Alloc( buffer, GCHandleType.Pinned );
		var bound = ThreadPoolBoundHandle.BindHandle( handle );
		var overlapped = bound.AllocateNativeOverlapped( ( error, _, native ) =>
		{
			bound.FreeNativeOverlapped( native );
			pinned.Free();
			if ( disposing ) return;
			if ( error != 0 ) broken[path] = error;
			else opened[path] = true;
			handle.Dispose();
		}, null, null );

		var at = (byte*)pinned.AddrOfPinnedObject();
		if ( DeviceIoControl( handle, RequestOplock, at, InputSize, at + InputSize, buffer.Length - InputSize, IntPtr.Zero, overlapped ) ) return 0;
		var error = Marshal.GetLastPInvokeError();
		if ( error == IoPending ) return 0;
		bound.FreeNativeOverlapped( overlapped );
		pinned.Free();
		handle.Dispose();
		return error;
	}

	public void Dispose()
	{
		disposing = true;
		lock ( handles ) foreach ( var handle in handles ) handle.Dispose();
		foreach ( var path in created )
		{
			try { File.Delete( path ); }
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
		}
	}

	const uint GenericRead = 0x80000000;
	const uint ShareAll = 0x7;
	const uint OpenExisting = 3;
	const uint FileFlagOverlapped = 0x40000000;
	const uint RequestOplock = 0x00090240;
	const byte CacheRead = 1, CacheWrite = 4;
	const int IoPending = 997;
	const byte InputSize = 12;

	[DllImport( "kernel32", SetLastError = true, CharSet = CharSet.Unicode )]
	static extern SafeFileHandle CreateFileW( string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template );

	[DllImport( "kernel32", SetLastError = true )]
	static extern unsafe bool DeviceIoControl( SafeFileHandle device, uint code, byte* input, int inputSize, byte* output, int outputSize, IntPtr returned, NativeOverlapped* overlapped );
}

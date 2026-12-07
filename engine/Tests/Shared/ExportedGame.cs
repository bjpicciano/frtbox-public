#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

public sealed class TempFolder : IDisposable
{
	public string Path { get; } = System.IO.Path.Combine( System.IO.Path.GetTempPath(), $"frtbox-export-test-{Guid.NewGuid():N}" );

	public TempFolder() => Directory.CreateDirectory( Path );

	public void Dispose()
	{
		if ( Environment.GetEnvironmentVariable( "FRTBOX_KEEP_TEST_EXPORT" ) == "1" )
		{
			Console.WriteLine( $"kept {Path}" );
			return;
		}

		for ( int attempt = 0; attempt < 5; attempt++ )
		{
			try
			{
				if ( Directory.Exists( Path ) ) Directory.Delete( Path, true );
				return;
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				Thread.Sleep( 500 );
			}
		}
	}
}

public static class ExportedGame
{
	public sealed record Result( int ExitCode, string Tail, IReadOnlyList<string> Modules, IReadOnlyList<string> Titles, TimeSpan Elapsed );

	public static string MoveAway( string export, string work )
	{
		var moved = Path.Combine( work, "elsewhere", "game" );
		Directory.CreateDirectory( Path.GetDirectoryName( moved )! );
		Directory.Move( export, moved );
		return moved;
	}

	static readonly string[] Scrubbed = ["FRTBOX_ENGINE", "FACEPUNCH_ENGINE", "FRTBOX_ASSETLIB_LIBRARY", "FRTBOX_IMPORT_CACHE_DIR", "FRTBOX_GAME_DIRECTORY", "FRTBOX_SDL3", "FRTBOX_STEAM", "FRTBOX_STEAM_API", "FRTBOX_QTGLUE_DIR", "FRTBOX_BACKEND_MODE", "FRTBOX_BACKEND_STRICT", "FRTBOX_REPORT_DIR", "FRTBOX_REPORT_NAME", "DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X64", "DOTNET_HOST_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath"];

	public static void TestEnvironment( ProcessStartInfo start, string folder, bool exported = true )
	{
		if ( exported )
		{
			foreach ( var v in Scrubbed ) start.Environment.Remove( v );
			start.Environment["FRTBOX_DEPS"] = Path.Combine( folder, "no-dependency-cache" );
		}
		start.Environment["FRTBOX_NO_USER_STATE"] = "1";
		start.Environment["FRTBOX_AUDIO_DEVICE"] = "null";
		start.Environment["FRTBOX_STEAM"] = "0";
		start.Environment["FRTBOX_FPS_MAX"] = "30";
		start.Environment["FRTBOX_FRAME_CAP"] = "30";
		start.Environment["VK_LOADER_LAYERS_DISABLE"] = "~implicit~";
	}

	public static async Task<Result> Run( string folder, string name, string[] arguments, TimeSpan timeout, IDictionary<string, string>? environment = null, Func<Process, Task>? drive = null )
	{
		var start = new ProcessStartInfo( Path.Combine( folder, OperatingSystem.IsWindows() ? $"{name}.exe" : name ) )
		{
			WorkingDirectory = Path.GetTempPath(),
			RedirectStandardError = true,
			RedirectStandardOutput = true,
			UseShellExecute = false,
			CreateNoWindow = true,
		};
		foreach ( var a in arguments ) start.ArgumentList.Add( a );
		TestEnvironment( start, folder );
		foreach ( var (k, v) in environment ?? new Dictionary<string, string>() ) start.Environment[k] = v;

		using var process = new Process { StartInfo = start };
		var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
		var clock = Stopwatch.StartNew();
		void Keep( string? line )
		{
			if ( line is null ) return;
			output.Enqueue( line );
			while ( output.Count > 20000 ) output.TryDequeue( out _ );
		}

		string Tail()
		{
			var lines = output.ToList();
			var errors = lines.Where( l => l.Contains( "Error", StringComparison.OrdinalIgnoreCase ) || l.Contains( "Exception" ) || l.Contains( "Failed" ) ).Take( 40 );
			return string.Join( "\n", errors.Append( "..." ).Concat( lines.TakeLast( 40 ) ) );
		}
		process.OutputDataReceived += ( _, e ) => Keep( e.Data );
		process.ErrorDataReceived += ( _, e ) => Keep( e.Data );

		clock.Restart();
		Assert.IsTrue( process.Start(), "Failed to start the exported game" );
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		var driving = drive is null ? Task.CompletedTask : Task.Run( () => drive( process ) );

		var modules = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var titles = new List<string>();
		using var timer = new CancellationTokenSource( timeout );
		try
		{
			while ( !process.HasExited )
			{
				try
				{
					process.Refresh();
					foreach ( ProcessModule m in process.Modules ) modules.Add( m.FileName );
					foreach ( var title in WindowTitles( process.Id ) )
						if ( !titles.Contains( title ) ) titles.Add( title );
				}
				catch ( Exception e ) when ( e is InvalidOperationException or System.ComponentModel.Win32Exception ) { }

				await Task.WhenAny( process.WaitForExitAsync( timer.Token ), Task.Delay( 250, timer.Token ) );
				timer.Token.ThrowIfCancellationRequested();
			}
		}
		catch ( OperationCanceledException )
		{
			process.Kill( entireProcessTree: true );
			Assert.Fail( $"The exported game didn't exit within {timeout} - killed it:\n{Tail()}" );
		}

		process.WaitForExit();
		await driving;
		return new Result( process.ExitCode, Tail(), [.. modules], titles, clock.Elapsed );
	}

	// "2026/11/30 15:11:38.5179	[Hosting] presented frame 1, 0.00 s after the first: ..." in the game's log

	// Other modules may be injected by the machine: drivers, overlays.
	public static void AssertSelfContained( Result run, string folder )
	{
		Assert.IsTrue( run.Modules.Any( m => m.EndsWith( "coreclr.dll", StringComparison.OrdinalIgnoreCase ) ), $"Couldn't see the exported game load .NET (it ran too briefly to see?): {string.Join( ", ", run.Modules )}" );

		var dotnet = Path.GetDirectoryName( Path.GetDirectoryName( Path.GetDirectoryName( Path.TrimEndingDirectorySeparator( System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory() ) ) ) )!;
		var deps = Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.LocalApplicationData ), "frtbox" );
		var outside = new[] { Checkout(), dotnet, deps };
		var shipped = Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ).Select( Path.GetFileName ).ToHashSet( StringComparer.OrdinalIgnoreCase );

		var foreign = run.Modules.Where( m => !m.StartsWith( folder, StringComparison.OrdinalIgnoreCase )
			&& (outside.Any( o => m.StartsWith( o, StringComparison.OrdinalIgnoreCase ) ) || shipped.Contains( Path.GetFileName( m ) )) ).ToList();
		Assert.AreEqual( 0, foreign.Count, $"The exported game loaded modules from outside its folder: {string.Join( ", ", foreign )}" );
	}

	// ASCII case folding is enough for paths compared as Windows does

	public static List<string> WindowTitles( int processId )
	{
		var titles = new List<string>();
		if ( !OperatingSystem.IsWindows() ) return titles;

		bool Visit( IntPtr window, IntPtr _ )
		{
			Native.GetWindowThreadProcessId( window, out var owner );
			if ( owner != processId ) return true;
			if ( Native.IsWindowVisible( window ) )
			{
				var text = new System.Text.StringBuilder( 512 );
				if ( Native.GetWindowTextW( window, text, text.Capacity ) > 0 ) titles.Add( text.ToString() );
			}
			Native.EnumChildWindows( window, Visit, IntPtr.Zero );
			return true;
		}

		Native.EnumWindows( Visit, IntPtr.Zero );
		return titles;
	}

	static class Native
	{
		public delegate bool EnumProc( IntPtr window, IntPtr parameter );

		[System.Runtime.InteropServices.DllImport( "user32.dll" )]
		public static extern bool EnumWindows( EnumProc callback, IntPtr parameter );

		[System.Runtime.InteropServices.DllImport( "user32.dll" )]
		public static extern bool EnumChildWindows( IntPtr parent, EnumProc callback, IntPtr parameter );

		[System.Runtime.InteropServices.DllImport( "user32.dll" )]
		public static extern bool IsWindowVisible( IntPtr window );

		[System.Runtime.InteropServices.DllImport( "user32.dll" )]
		public static extern uint GetWindowThreadProcessId( IntPtr window, out int processId );

		[System.Runtime.InteropServices.DllImport( "user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode )]
		public static extern int GetWindowTextW( IntPtr window, System.Text.StringBuilder text, int capacity );
	}

	public static string Checkout()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
			if ( Directory.Exists( Path.Combine( dir.FullName, "engine" ) ) && Directory.Exists( Path.Combine( dir.FullName, "game", "core" ) ) )
				return dir.FullName + Path.DirectorySeparatorChar;
		throw new DirectoryNotFoundException( "no checkout above the test binaries" );
	}

	public static (int Width, int Height, byte[] Rgba) ReadPng( byte[] png )
	{
		int pos = 8, width = 0, height = 0, channels = 0;
		var data = new MemoryStream();
		while ( pos + 8 <= png.Length )
		{
			int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian( png.AsSpan( pos ) );
			var type = System.Text.Encoding.ASCII.GetString( png, pos + 4, 4 );
			var body = png.AsSpan( pos + 8, length );
			if ( type == "IHDR" )
			{
				width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian( body );
				height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian( body[4..] );
				if ( body[8] != 8 || body[12] != 0 || body[9] is not (2 or 6) ) throw new InvalidDataException( "only 8-bit RGB or RGBA PNGs without interlacing are read" );
				channels = body[9] == 6 ? 4 : 3;
			}
			else if ( type == "IDAT" ) data.Write( body );
			else if ( type == "IEND" ) break;
			pos += 12 + length;
		}

		data.Position = 0;
		using var z = new ZLibStream( data, CompressionMode.Decompress );
		var raw = new MemoryStream();
		z.CopyTo( raw );
		var bytes = raw.ToArray();

		int stride = width * channels;
		var rows = new byte[height * stride];
		for ( int y = 0; y < height; y++ )
		{
			int filter = bytes[y * (stride + 1)];
			for ( int x = 0; x < stride; x++ )
			{
				int a = x >= channels ? rows[y * stride + x - channels] : 0;
				int b = y > 0 ? rows[(y - 1) * stride + x] : 0;
				int c = x >= channels && y > 0 ? rows[(y - 1) * stride + x - channels] : 0;
				int value = bytes[y * (stride + 1) + 1 + x];
				rows[y * stride + x] = (byte)(filter switch
				{
					1 => value + a,
					2 => value + b,
					3 => value + (a + b) / 2,
					4 => value + Paeth( a, b, c ),
					_ => value,
				});
			}
		}

		var rgba = new byte[width * height * 4];
		for ( int i = 0; i < width * height; i++ )
		{
			rgba[i * 4] = rows[i * channels];
			rgba[i * 4 + 1] = rows[i * channels + 1];
			rgba[i * 4 + 2] = rows[i * channels + 2];
			rgba[i * 4 + 3] = channels == 4 ? rows[i * channels + 3] : (byte)255;
		}
		return (width, height, rgba);

		static int Paeth( int a, int b, int c )
		{
			int p = a + b - c, pa = Math.Abs( p - a ), pb = Math.Abs( p - b ), pc = Math.Abs( p - c );
			return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
		}
	}
}

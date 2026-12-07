using System.Diagnostics;

namespace Frtbox.Test.Client;

sealed class Client : IDisposable
{
	// Not FRTBOX_ENGINE first: a hand-run test inherits the user-level value, which names whichever checkout's launcher ran last.
	public static string GameFolder { get; } = FindGame();

	readonly string folder;
	readonly StringWriter output = new();

	public string Capture { get; }

	public string Output => output.ToString();

	public int? ExitCode { get; private set; }

	Client( string folder )
	{
		this.folder = folder;
		Capture = Path.Combine( folder, "capture.png" );
	}

	public static Client Run( string template, int frame, TimeSpan timeout, Action<Process> whileRunning = null, Action<ProcessStartInfo> configure = null, Action<string> prepare = null, string game = null )
	{
		game ??= GameFolder;
		var exe = Path.Combine( game, OperatingSystem.IsWindows() ? "frtbox.exe" : "frtbox" );
		BuildOutput.Require( exe );

		var client = new Client( Path.Combine( Path.GetTempPath(), "frtbox-client-tests", Guid.NewGuid().ToString( "N" ) ) );
		var project = CopyTemplate( template, client.folder );
		prepare?.Invoke( Path.GetDirectoryName( project ) );

		var info = new ProcessStartInfo( exe )
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = game,
		};
		info.ArgumentList.Add( "+game" );
		info.ArgumentList.Add( project );
		Environment( info );
		info.Environment["FRTBOX_CAPTURE"] = client.Capture;
		info.Environment["FRTBOX_CAPTURE_FRAME"] = frame.ToString();

		configure?.Invoke( info );

		using var process = new Process { StartInfo = info };
		process.OutputDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( client.output ) client.output.WriteLine( e.Data ); };
		process.ErrorDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( client.output ) client.output.WriteLine( e.Data ); };
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();

		var clock = Stopwatch.StartNew();
		try
		{
			while ( clock.Elapsed < timeout && !process.HasExited && !Written( client.Capture ) )
			{
				whileRunning?.Invoke( process );
				Thread.Sleep( 250 );
			}
		}
		finally
		{
			if ( process.HasExited ) client.ExitCode = process.ExitCode;
			else process.Kill( entireProcessTree: true );
			process.WaitForExit( 10_000 );
		}

		return client;
	}

	// A game client otherwise starts Steam's client API on its first Steam call, and Steam's implicit Vulkan layer records pipelines into its own install.
	internal static void Environment( ProcessStartInfo info )
	{
		info.Environment["FRTBOX_NO_USER_STATE"] = "1";
		info.Environment["FRTBOX_WINDOW"] = "offscreen";
		info.Environment["FRTBOX_AUDIO_DEVICE"] = "null";
		info.Environment["FRTBOX_STEAM"] = "0";
		info.Environment["VK_LOADER_LAYERS_DISABLE"] = "~implicit~";
		if ( System.Environment.GetEnvironmentVariable( "FRTBOX_TEST_VULKAN" ) == "lavapipe" )
		{
			var icd = Path.Combine( GameFolder, "bin", "win64", "lvp_icd.x86_64.json" );
			BuildOutput.Require( icd, $"Lavapipe isn't staged: {icd}" );
			info.Environment["VK_DRIVER_FILES"] = icd;
			info.Environment["LP_NUM_THREADS"] = "4";
		}
	}

	// Whole: a PNG ends with its IEND chunk
	internal static bool Written( string png )
	{
		try
		{
			var bytes = File.ReadAllBytes( png );
			return bytes.Length > 12 && bytes.AsSpan( bytes.Length - 8, 4 ).SequenceEqual( "IEND"u8 );
		}
		catch ( IOException )
		{
			return false;
		}
	}

	internal static string CopyTemplate( string template, string folder )
	{
		var source = Path.Combine( GameFolder, "templates", template );
		foreach ( var file in Directory.EnumerateFiles( source, "*", SearchOption.AllDirectories ) )
		{
			var target = Path.Combine( folder, "project", Path.GetRelativePath( source, file ) );
			Directory.CreateDirectory( Path.GetDirectoryName( target ) );
			File.Copy( file, target );
		}

		var placeholder = Path.Combine( folder, "project", "$ident.sbproj" );
		var project = Path.Combine( folder, "project", "testgame.sbproj" );
		File.WriteAllText( project, File.ReadAllText( placeholder ).Replace( $"\"{template}\"", "\"testgame\"" ) );
		File.Delete( placeholder );
		return project;
	}

	static string FindGame()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			var game = Path.Combine( dir.FullName, "game" );
			if ( Directory.Exists( Path.Combine( game, "templates" ) ) ) return game;
		}

		return System.Environment.GetEnvironmentVariable( "FRTBOX_ENGINE" ) is { Length: > 0 } engine ? engine : null;
	}

	public void Dispose()
	{
		try { Directory.Delete( folder, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
	}
}

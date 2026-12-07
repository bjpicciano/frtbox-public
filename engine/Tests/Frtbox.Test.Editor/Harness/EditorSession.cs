using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frtbox.Test.Editor;

sealed class EditorSession : IDisposable
{
	public static string RepoRoot { get; } = FindRoot();
	public static string Game => Path.Combine( RepoRoot, "game" );
	static string Executable => OperatingSystem.IsWindows() ? "frtbox-dev.exe" : "frtbox-dev";

	readonly Process process;
	readonly List<string> output = [];

	public McpPipe Mcp { get; }

	static string FindRoot()
	{
		var dir = new DirectoryInfo( AppContext.BaseDirectory );
		while ( dir is not null && !File.Exists( Path.Combine( dir.FullName, "engine", "manifest.def" ) ) ) dir = dir.Parent;
		return dir?.FullName ?? throw new DirectoryNotFoundException( "no repository root above " + AppContext.BaseDirectory );
	}

	public static void RequireBuilt()
	{
		BuildOutput.Require( Path.Combine( Game, Executable ) );
		BuildOutput.Require( Path.Combine( Game, "bin", OperatingSystem.IsWindows() ? "win64" : "linuxsteamrt64", OperatingSystem.IsWindows() ? "toolframework2.dll" : "libtoolframework2.so" ), "The editor's Qt glue isn't installed (SboxBuild build installs it)" );
	}

	public EditorSession( string project, TimeSpan startupTimeout, string? game = null )
	{
		game ??= Game;
		var info = new ProcessStartInfo( Path.Combine( game, Executable ) )
		{
			WorkingDirectory = game,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		foreach ( var arg in new[] { "-project", project, "-nosteam", "-logconsole", "+net_local_port", FreeTcpPort().ToString() } ) info.ArgumentList.Add( arg );
		info.Environment["FRTBOX_EDITOR_AUTOMATION"] = "1";
		info.Environment["FRTBOX_NO_USER_STATE"] = "1";
		info.Environment["FRTBOX_STEAM"] = "0";
		info.Environment["FRTBOX_AUDIO_DEVICE"] = "null";
		info.Environment["VK_LOADER_LAYERS_DISABLE"] = "~implicit~";
		info.Environment["QT_QPA_PLATFORM"] = "offscreen";
		info.Environment["FRTBOX_ENGINE"] = game;

		process = new Process { StartInfo = info };
		process.OutputDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( output ) output.Add( e.Data ); };
		process.ErrorDataReceived += ( _, e ) => { if ( e.Data is not null ) lock ( output ) output.Add( e.Data ); };
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();

		// A modal dialog during startup (a compile failure's) would wait for a click that never comes
		bool Modal()
		{
			lock ( output ) return output.Any( x => x.Contains( "[automation] window shown:" ) && x.Contains( ") modal" ) );
		}
		var mcp = McpPipe.Connect( process, startupTimeout, Modal );
		if ( mcp is null )
		{
			var why = process.HasExited ? $"exited with {process.ExitCode} during startup" : Modal() ? "stopped at a modal dialog during startup" : $"didn't finish starting within {startupTimeout}";
			Kill();
			Assert.Fail( $"The editor {why}:\n{Tail( 80 )}" );
		}

		Mcp = mcp!;
		try { PipelineCaches.Claim( project, Mcp.Run( PipelineCaches.FolderScript, TimeSpan.FromSeconds( 30 ) ).Trim() ); }
		catch ( Exception e ) when ( e is IOException or TimeoutException or InvalidOperationException ) { }
	}

	static int FreeTcpPort()
	{
		using var listener = new System.Net.Sockets.TcpListener( System.Net.IPAddress.Loopback, 0 );
		listener.Start();
		return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
	}

	public string Tail( int lines )
	{
		lock ( output ) return string.Join( "\n", output.Skip( Math.Max( 0, output.Count - lines ) ) );
	}

	public int Quit( TimeSpan timeout )
	{
		try { Mcp.Run( "Editor.EditorUtility.Quit(); return \"quitting\";" ); }
		catch ( IOException ) { }

		Mcp.Dispose();
		if ( !process.WaitForExit( timeout ) )
		{
			Kill();
			Assert.Fail( $"The editor didn't exit within {timeout} of quitting:\n{Tail( 60 )}" );
		}

		process.WaitForExit();
		return process.ExitCode;
	}

	void Kill()
	{
		try { if ( !process.HasExited ) process.Kill( entireProcessTree: true ); }
		catch ( InvalidOperationException ) { }
		process.WaitForExit( 10000 );
	}

	public void Dispose()
	{
		Mcp?.Dispose();
		Kill();
		process.Dispose();
	}
}

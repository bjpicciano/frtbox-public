using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Frtbox.Test.Client;

sealed class GameProcess : IDisposable
{
	readonly Process process;
	readonly List<string> lines = [];
	readonly string name;
	readonly string scripts = Path.Combine( Path.GetTempPath(), "frtbox-client-tests", $"scripts-{Guid.NewGuid():N}" );
	int scriptCount;

	GameProcess( string name, Process process )
	{
		this.name = name;
		this.process = process;
	}

	public Process Process => process;

	public string Name => name;

	public string Output
	{
		get { lock ( lines ) return $"--- {name} ---\n{string.Join( '\n', lines )}"; }
	}

	public static GameProcess Server( string project, int localPort, params string[] extra ) =>
		Start( "server", OperatingSystem.IsWindows() ? "frtbox-server.exe" : "frtbox-server", [ "+game", project, "+net_allow_local", "1", "+net_local_port", localPort.ToString(), .. extra ] );

	public static GameProcess Other( string name, string exe, string workingDirectory, IDictionary<string, string> environment, params string[] args )
	{
		var info = new ProcessStartInfo( exe ) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = workingDirectory };
		foreach ( var arg in args ) info.ArgumentList.Add( arg );
		foreach ( var (key, value) in environment ) info.Environment[key] = value;
		var process = new Process { StartInfo = info };
		var other = new GameProcess( name, process );
		process.OutputDataReceived += ( _, e ) => other.Add( e.Data );
		process.ErrorDataReceived += ( _, e ) => other.Add( e.Data );
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		return other;
	}

	public static GameProcess Player( string name, string project, int localPort, bool mcp = false, params string[] extra ) =>
		Start( name, ClientExe, [ "+game", project, "+net_local_port", localPort.ToString(), "-logconsole", .. mcp ? new[] { "-mcp" } : [], .. extra ] );

	static string ClientExe => OperatingSystem.IsWindows() ? "frtbox.exe" : "frtbox";

	static string Cli => Path.Combine( Client.GameFolder ?? "", "bin", "managed", OperatingSystem.IsWindows() ? "frtbox-cli.exe" : "frtbox-cli" );

	public string RunScript( string code, out string error, int timeoutSeconds = 60 )
	{
		BuildOutput.Require( Cli );
		Directory.CreateDirectory( scripts );
		var script = Path.Combine( scripts, $"script-{Interlocked.Increment( ref scriptCount )}.cs" );
		File.WriteAllText( script, code );
		var info = new ProcessStartInfo( Cli ) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach ( var arg in new[] { "--connect", process.Id.ToString(), "--call", "run_csharp", JsonSerializer.Serialize( new { path = script } ) } ) info.ArgumentList.Add( arg );
		info.Environment["FRTBOX_NO_USER_STATE"] = "1";

		using var cli = Process.Start( info );
		var stdout = cli.StandardOutput.ReadToEndAsync();
		var stderr = cli.StandardError.ReadToEndAsync();
		if ( !cli.WaitForExit( timeoutSeconds * 1000 ) )
		{
			cli.Kill( entireProcessTree: true );
			error = $"run_csharp didn't answer in {timeoutSeconds} s";
			return null;
		}

		var text = stdout.Result.Trim();
		error = cli.ExitCode == 0 ? null : $"{text} {stderr.Result.Trim()}".Trim();
		return cli.ExitCode == 0 ? text : null;
	}

	public string LastError { get; private set; }

	public string WaitForScript( string code, Func<string, bool> done, TimeSpan timeout )
	{
		var clock = Stopwatch.StartNew();
		string last = null;
		while ( clock.Elapsed < timeout && !process.HasExited )
		{
			var result = RunScript( code, out var error );
			if ( result is null ) LastError = error;
			last = result ?? last;
			if ( last is not null && done( last ) ) return last;
			Thread.Sleep( 2000 );
		}

		return last;
	}

	static GameProcess Start( string name, string exe, params string[] args )
	{
		var path = Path.Combine( Client.GameFolder ?? "", exe );
		BuildOutput.Require( path );

		var info = new ProcessStartInfo( path )
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = Client.GameFolder,
		};
		foreach ( var arg in args ) info.ArgumentList.Add( arg );
		info.Environment["FRTBOX_NO_USER_STATE"] = "1";
		info.Environment["FRTBOX_STEAM"] = "0";
		info.Environment["FRTBOX_AUDIO_DEVICE"] = "null";
		info.Environment["FRTBOX_WINDOW"] = "offscreen";

		var process = new Process { StartInfo = info };
		var game = new GameProcess( name, process );
		process.OutputDataReceived += ( _, e ) => game.Add( e.Data );
		process.ErrorDataReceived += ( _, e ) => game.Add( e.Data );
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		return game;
	}

	void Add( string line )
	{
		if ( line is null ) return;
		lock ( lines )
		{
			lines.Add( line );
			Monitor.PulseAll( lines );
		}
	}

	public string WaitFor( string text, int seconds, int from = 0 )
	{
		var deadline = DateTime.UtcNow.AddSeconds( seconds );
		lock ( lines )
		{
			while ( true )
			{
				for ( int i = from; i < lines.Count; i++ )
					if ( lines[i].Contains( text, StringComparison.Ordinal ) ) return lines[i];
				var left = deadline - DateTime.UtcNow;
				if ( left <= TimeSpan.Zero || process.HasExited ) return null;
				Monitor.Wait( lines, left < TimeSpan.FromSeconds( 1 ) ? left : TimeSpan.FromSeconds( 1 ) );
			}
		}
	}

	public int Lines { get { lock ( lines ) return lines.Count; } }

	public List<string> All( string text )
	{
		lock ( lines ) return lines.Where( x => x.Contains( text, StringComparison.Ordinal ) ).ToList();
	}

	public static int FreeTcpPort()
	{
		using var listener = new TcpListener( IPAddress.Loopback, 0 );
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	public void Dispose()
	{
		try
		{
			if ( !process.HasExited ) process.Kill( entireProcessTree: true );
			process.WaitForExit( 10_000 );
		}
		catch ( InvalidOperationException ) { }
		process.Dispose();
		try { Directory.Delete( scripts, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
	}
}

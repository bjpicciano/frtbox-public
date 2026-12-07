using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Frtbox.Test.Steam;

sealed class PeerProcess : IDisposable
{
	readonly Process process;
	readonly BlockingCollection<(string Key, string Value)> reports = new();
	readonly StringBuilder output = new();
	readonly List<(string Key, string Value)> seen = [];

	public string Name { get; }

	PeerProcess( string name, Process process )
	{
		Name = name;
		this.process = process;
	}

	public static PeerProcess Start( string name, params string[] args ) => Start( name, null, args );

	public static PeerProcess Start( string name, IDictionary<string, string> environment, params string[] args )
	{
		var info = new ProcessStartInfo( Environment.GetEnvironmentVariable( "DOTNET_HOST_PATH" ) ?? "dotnet" )
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = SteamGate.GameFolder,
		};

		info.ArgumentList.Add( "exec" );
		info.ArgumentList.Add( typeof( Peer ).Assembly.Location );
		foreach ( var a in args ) info.ArgumentList.Add( a );

		info.Environment[Frtbox.EngineLocation.Variable] = SteamGate.GameFolder;
		info.Environment["FRTBOX_STEAM"] = "1";
		info.Environment["FRTBOX_NO_USER_STATE"] = "1";
		info.Environment["FRTBOX_REPORT_DIR"] = SteamGate.ReportFolder;
		foreach ( var (k, v) in environment ?? new Dictionary<string, string>() ) info.Environment[k] = v;

		var process = new Process { StartInfo = info, EnableRaisingEvents = true };
		var peer = new PeerProcess( name, process );
		process.OutputDataReceived += ( _, e ) => peer.OnLine( e.Data );
		process.ErrorDataReceived += ( _, e ) => peer.OnLine( e.Data );
		process.Exited += ( _, _ ) => peer.reports.Add( ("exit", "") );
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		return peer;
	}

	void OnLine( string line )
	{
		if ( line is null ) return;
		lock ( output ) output.AppendLine( line );

		if ( !line.StartsWith( '@' ) ) return;
		var space = line.IndexOf( ' ' );
		reports.Add( space < 0 ? (line[1..], "") : (line[1..space], line[(space + 1)..]) );
	}

	public string WaitFor( string key, double seconds )
	{
		lock ( seen )
		{
			var earlier = seen.FindIndex( x => x.Key == key );
			if ( earlier >= 0 )
			{
				var v = seen[earlier].Value;
				seen.RemoveAt( earlier );
				return v;
			}
		}

		var end = DateTime.UtcNow.AddSeconds( seconds );
		while ( DateTime.UtcNow < end )
		{
			if ( !reports.TryTake( out var r, 100 ) ) continue;
			if ( r.Key == key ) return r.Value;
			if ( r.Key == "exit" ) { reports.Add( r ); return null; }
			lock ( seen ) seen.Add( r );
		}

		return null;
	}

	public string[] All( string key )
	{
		Drain();
		lock ( seen ) return seen.Where( x => x.Key == key ).Select( x => x.Value ).ToArray();
	}

	void Drain()
	{
		while ( reports.TryTake( out var r ) )
		{
			if ( r.Key == "exit" ) { reports.Add( r ); break; }
			lock ( seen ) seen.Add( r );
		}
	}

	public void Send( string command )
	{
		try
		{
			if ( !process.HasExited ) process.StandardInput.WriteLine( command );
		}
		catch ( IOException ) { }
	}

	public bool WaitForExit( double seconds ) => process.WaitForExit( TimeSpan.FromSeconds( seconds ) );

	public int ExitCode => process.HasExited ? process.ExitCode : -1;

	public string Output
	{
		get { lock ( output ) return output.ToString(); }
	}

	public void Dispose()
	{
		try
		{
			if ( !process.HasExited )
			{
				Send( "quit" );
				if ( !process.WaitForExit( TimeSpan.FromSeconds( 15 ) ) ) process.Kill( entireProcessTree: true );
			}
			process.WaitForExit( TimeSpan.FromSeconds( 5 ) );
		}
		catch ( InvalidOperationException ) { }
		finally
		{
			process.Dispose();
		}

		Console.WriteLine( $"----- {Name} -----" );
		Console.WriteLine( Output );
	}

	public static int FreeUdpPort()
	{
		using var socket = new UdpClient( new IPEndPoint( IPAddress.Loopback, 0 ) );
		return ((IPEndPoint)socket.Client.LocalEndPoint).Port;
	}
}

// These tests sign in to the machine's Steam account, which nothing may do unasked: they run only with FRTBOX_STEAM=1
static class SteamGate
{
	static readonly Lazy<(string Problem, ulong SteamId)> probe = new( Probe, LazyThreadSafetyMode.ExecutionAndPublication );

	public static string GameFolder => Frtbox.EngineLocation.InProcess();

	public static string ReportFolder => Path.Combine( Path.GetTempPath(), "frtbox-steam-tests" );

	public static ulong SteamId => probe.Value.SteamId;

	public static void Require()
	{
		if ( probe.Value.Problem is { } problem ) Assert.Inconclusive( problem );
	}

	static (string, ulong) Probe()
	{
		if ( Environment.GetEnvironmentVariable( "FRTBOX_STEAM" ) != "1" )
			return ("These tests sign in to this machine's Steam account: set FRTBOX_STEAM=1 to run them", 0);

		if ( string.IsNullOrEmpty( GameFolder ) || !Directory.Exists( GameFolder ) )
			return ($"{Frtbox.EngineLocation.Variable} is not set to the game folder", 0);

		var library = OperatingSystem.IsWindows() ? Path.Combine( GameFolder, "bin", "win64", "steam_api64.dll" ) : Path.Combine( GameFolder, "bin", "linuxsteamrt64", "libsteam_api.so" );
		if ( !File.Exists( library ) )
			return ($"The Steamworks redistributable is missing ({library}): run engine/Frtbox.Backend.Steam/fetch_deps.py --install game", 0);

		// Steam is used only where it already runs, signed in: nothing here starts it
		if ( OperatingSystem.IsWindows() && Process.GetProcessesByName( "steam" ).Length == 0 )
			return ("The Steam client isn't running: these tests use it only when it already runs, signed in, and never start it", 0);

		using var peer = PeerProcess.Start( "identity probe", "identity" );
		var steamId = peer.WaitFor( "steamid", 60 );
		if ( steamId is not null && peer.WaitFor( "loggedon", 10 ) is not "True" and not "true" )
			return ($"The Steam client isn't signed in to Steam (logged on: {peer.All( "loggedon" ).FirstOrDefault() ?? "no answer"})", 0);
		if ( steamId is null )
		{
			peer.WaitForExit( 10 );
			var why = peer.All( "nosteam" ).FirstOrDefault() ?? "no answer";
			var log = string.Join( " | ", peer.Output.Split( '\n' ).Where( x => x.Contains( "Steam" ) ).Select( x => x.Trim() ).Take( 5 ) );
			return ($"Steam is not usable: {why}. {log}", 0);
		}

		return (null, ulong.Parse( steamId ));
	}
}

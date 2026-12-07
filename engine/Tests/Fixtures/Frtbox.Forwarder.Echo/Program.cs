using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

// Reports, on standard output, the arguments it received (one per line), its working directory, the FORWARDER_TEST
// variable and everything on standard input; writes a line to standard error; and exits with the code after --exit.
// --sleep prints its process id and waits a minute, for tests that kill whatever started it. --spawn starts a copy of
// itself with --sleep, prints that copy's id and exits, for tests of what outlives its parent.

if ( args.Length > 0 && args[0] == "--sleep" )
{
	Console.WriteLine( $"pid:{Environment.ProcessId}" );
	Console.Out.Flush();
	Thread.Sleep( TimeSpan.FromMinutes( 1 ) );
	return 0;
}

if ( args.Length > 0 && args[0] == "--spawn" )
{
	var grandchild = Process.Start( new ProcessStartInfo( Environment.ProcessPath, "--sleep" ) { UseShellExecute = false } );
	Console.WriteLine( $"grandchild:{grandchild.Id}" );
	return 0;
}

foreach ( var arg in args )
	Console.WriteLine( $"arg:{arg}" );

Console.WriteLine( $"cwd:{Directory.GetCurrentDirectory()}" );
Console.WriteLine( $"env:{Environment.GetEnvironmentVariable( "FORWARDER_TEST" )}" );
Console.WriteLine( $"in:{Console.In.ReadToEnd()}" );
Console.Error.WriteLine( "err:to standard error" );

var exit = Array.IndexOf( args, "--exit" );
return exit >= 0 && exit + 1 < args.Length ? int.Parse( args[exit + 1] ) : 0;

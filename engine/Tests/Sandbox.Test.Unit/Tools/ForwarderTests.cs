using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Tools;

// A forwarder named "game:" is the single-file build in game/, which ships; the others are the plain builds in engine/bin/forwarder
[TestClass]
public class ForwarderTests
{
	static readonly string Built = FindBuilt();

	static string FindBuilt()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
			if ( File.Exists( Path.Combine( dir.FullName, "Sandbox-Engine.slnx" ) ) )
				return Path.Combine( dir.FullName, "bin", "forwarder" );

		return null;
	}

	static string Stage( string forwarder, string name = "sbox-echo.exe" )
	{
		if ( !OperatingSystem.IsWindows() )
			Assert.Inconclusive( "The forwarders are executables only on Windows; elsewhere the build writes shell scripts." );

		if ( Built is null || !File.Exists( Path.Combine( Built, "frtbox-echo.exe" ) ) )
			Assert.Inconclusive( $"The echo fixture is not built in {Built}." );

		var published = forwarder.StartsWith( "game:" ) ? Path.Combine( Built, "..", "..", "..", "game", forwarder["game:".Length..] ) : null;
		var source = published ?? Path.Combine( Built, forwarder + ".exe" );
		if ( !File.Exists( source ) )
			Assert.Inconclusive( $"{source} is not built." );

		var dir = Directory.CreateTempSubdirectory( "forwarder-test-" ).FullName;
		File.Copy( source, Path.Combine( dir, name ) );
		var files = new[] { "frtbox-echo.exe", "frtbox-echo.dll", "frtbox-echo.runtimeconfig.json" };
		if ( published is null )
			files = [forwarder + ".dll", forwarder + ".runtimeconfig.json", .. files];
		foreach ( var file in files )
			File.Copy( Path.Combine( Built, file ), Path.Combine( dir, file ) );

		Directory.CreateDirectory( Path.Combine( dir, "work" ) );
		return dir;
	}

	static (int ExitCode, string[] Output, string Error) Run( string dir, string name, IEnumerable<string> args, string input )
	{
		var start = new ProcessStartInfo( Path.Combine( dir, name ) )
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = Path.Combine( dir, "work" ),
		};
		foreach ( var arg in args )
			start.ArgumentList.Add( arg );
		start.Environment["FORWARDER_TEST"] = "passed through";

		using var process = Process.Start( start )!;
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		process.StandardInput.Write( input );
		process.StandardInput.Close();

		if ( !process.WaitForExit( 30_000 ) )
		{
			process.Kill( true );
			Assert.Fail( "The forwarder did not finish within 30 seconds." );
		}

		return (process.ExitCode, output.Result.ReplaceLineEndings( "\n" ).TrimEnd( '\n' ).Split( '\n' ), error.Result.Trim());
	}

	static void Delete( string dir )
	{
		try { Directory.Delete( dir, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
	}

	static readonly string[] Arguments = ["plain", "with space", "with \"quotes\"", "trailing\\", "back\\slash \\\" mix", "", "--exit", "7"];

	[TestMethod]
	[DataRow( "frtbox-forwarder-console" )]
	[DataRow( "game:sbox.exe" )]
	public void PassesArgumentsStreamsEnvironmentAndExitCodeThrough( string forwarder )
	{
		var dir = Stage( forwarder );
		try
		{
			var (exit, output, error) = Run( dir, "sbox-echo.exe", Arguments, "line one\nline two" );

			Assert.AreEqual( 7, exit );
			CollectionAssert.AreEqual( Arguments.Select( x => $"arg:{x}" ).ToArray(), output.Take( Arguments.Length ).ToArray() );
			Assert.AreEqual( $"cwd:{Path.Combine( dir, "work" )}", output[Arguments.Length] );
			Assert.AreEqual( "env:passed through", output[Arguments.Length + 1] );
			Assert.AreEqual( "in:line one", output[Arguments.Length + 2] );
			Assert.AreEqual( "line two", output[Arguments.Length + 3] );
			Assert.AreEqual( "err:to standard error", error );
		}
		finally
		{
			Delete( dir );
		}
	}
}

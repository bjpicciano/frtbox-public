using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using static Facepunch.Constants;

namespace Facepunch.Frtbox;

// No --inputbubble: each image binds to the others by name at run time, so an image whose dependencies were rebuilt still runs (code that no longer fits is jitted).
internal static class ReadyToRun
{
	public static bool Enabled => Environment.GetEnvironmentVariable( "FRTBOX_READY_TO_RUN" ) != "0";

	public static string StoreFolder( string root ) => Path.Combine( root, "engine", ".intermediate", "readytorun" );

	public static ExitCode Run()
	{
		var root = Directory.GetCurrentDirectory();
		if ( !OperatingSystem.IsWindows() )
		{
			Log.Info( "ReadyToRun: not on this platform (crossgen2 is pinned for Windows only)" );
			return ExitCode.Success;
		}

		if ( !Enabled )
		{
			Log.Info( "ReadyToRun: off for this run (FRTBOX_READY_TO_RUN=0); the engine's assemblies stay IL" );
			return ExitCode.Success;
		}

		var clock = Stopwatch.StartNew();
		var crossgen = Crossgen( root );
		if ( crossgen is null )
		{
			Log.Error( "ReadyToRun: nativedeps.py tool crossgen2 failed" );
			return ExitCode.Failure;
		}

		var managed = Path.Combine( root, "game", "bin", "managed" );
		// Packages too: they ship as IL, and an editor's first compile would otherwise JIT all of Roslyn
		var candidates = Directory.EnumerateFiles( managed, "*.dll" ).Order( StringComparer.OrdinalIgnoreCase ).ToList();
		var store = StoreFolder( root );
		Directory.CreateDirectory( store );
		var framework = RuntimeEnvironment.GetRuntimeDirectory();
		var version = CrossgenVersion( crossgen );
		var kept = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		int compiled = 0, fromStore = 0, current = 0, failed = 0;

		foreach ( var dll in candidates )
		{
			var kind = ReadyToRunImages.Kind( dll );
			if ( kind == ReadyToRunImages.ImageKind.ReadyToRun )
			{
				current++;
				kept.UnionWith( Directory.EnumerateFiles( store, $"{Path.GetFileName( dll )}.*.r2r" ).Select( Path.GetFileName ) );
				continue;
			}

			if ( kind != ReadyToRunImages.ImageKind.IlOnly ) continue;

			var stored = Path.Combine( store, ReadyToRunImages.StoreName( Path.GetFileName( dll ), File.ReadAllBytes( dll ), version ) );
			kept.Add( Path.GetFileName( stored ) );
			if ( !File.Exists( stored ) )
			{
				if ( !Compile( crossgen, dll, stored, managed, framework ) )
				{
					failed++;
					continue;
				}

				compiled++;
			}
			else fromStore++;

			Replace( stored, dll );
		}

		// Images of IL this checkout no longer has
		foreach ( var old in Directory.EnumerateFiles( store, "*.r2r" ).Where( f => !kept.Contains( Path.GetFileName( f ) ) ) )
		{
			try { File.Delete( old ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
		}

		Log.Info( $"ReadyToRun: {compiled} compiled, {fromStore} from the store, {current} current{(failed > 0 ? $", {failed} left as IL (crossgen2 failed)" : "")}, of {candidates.Count} assemblies, in {clock.Elapsed.TotalSeconds:0} s" );
		return ExitCode.Success;
	}

	static bool Compile( string crossgen, string dll, string stored, string managed, string framework )
	{
		var response = stored + ".rsp";
		var output = stored + ".tmp";
		var lines = new List<string> { $"\"{dll}\"", $"-o:\"{output}\"", "--targetos:windows", "--targetarch:x64", "-O", $"--parallelism:{Environment.ProcessorCount}" };
		lines.AddRange( Directory.EnumerateFiles( managed, "*.dll" ).Where( r => !string.Equals( r, dll, StringComparison.OrdinalIgnoreCase ) ).Select( r => $"-r:\"{r}\"" ) );
		lines.Add( $"-r:\"{Path.Combine( framework, "*.dll" )}\"" );
		File.WriteAllLines( response, lines );
		try
		{
			var ok = Utility.RunProcess( crossgen, $"\"@{response}\"", timeoutMs: 15 * 60 * 1000, onDataReceived: ( _, _ ) => { } ) && File.Exists( output );
			if ( !ok )
			{
				Log.Warning( $"ReadyToRun: crossgen2 failed on {Path.GetFileName( dll )}; it stays IL" );
				return false;
			}

			File.Move( output, stored, true );
			return true;
		}
		finally
		{
			File.Delete( response );
			if ( File.Exists( output ) ) File.Delete( output );
		}
	}

	// A file a running process holds is left as IL: it still runs, jitted.
	static void Replace( string image, string dll )
	{
		for ( int attempt = 0; attempt < 5; attempt++ )
		{
			try
			{
				ReadyToRunImages.Put( image, dll );
				return;
			}
			catch ( IOException ) when ( attempt < 4 )
			{
				System.Threading.Thread.Sleep( 500 );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				Log.Warning( $"ReadyToRun: {Path.GetFileName( dll )} is in use; it stays IL this time ({e.Message})" );
				return;
			}
		}
	}

	static string Crossgen( string root )
	{
		string path = null;
		var python = OperatingSystem.IsWindows() ? "python" : "python3";
		var ok = Utility.RunProcess( python, "-I engine/Tools/NativeDeps/nativedeps.py tool crossgen2", root, timeoutMs: 15 * 60 * 1000,
			onDataReceived: ( _, e ) => { if ( e.Data is { Length: > 0 } line && line.EndsWith( ".exe", StringComparison.OrdinalIgnoreCase ) ) path = line.Trim(); } );
		return ok && path is not null && File.Exists( path ) ? path : null;
	}

	static string CrossgenVersion( string crossgen ) => FileVersionInfo.GetVersionInfo( crossgen ).FileVersion ?? new FileInfo( crossgen ).Length.ToString();
}

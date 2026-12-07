using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Frtbox.Export;

static class Program
{
	static readonly IAssetShipping Assets = new ImportCacheShipping();

	static int Main( string[] args )
	{
		if ( args.Length < 2 || args[0] != "prepare" )
		{
			Console.Error.WriteLine( "usage: frtbox-export prepare <export folder> [--keep-sources] [--server] [--report <file.json>]" );
			return 1;
		}

		var folder = Path.GetFullPath( args[1] );
		var keepSources = args.Contains( "--keep-sources" );
		// A dedicated server draws nothing: no window, so no SDL3
		var server = args.Contains( "--server" );
		var reportIndex = Array.IndexOf( args, "--report" );
		var reportFile = reportIndex >= 0 && reportIndex + 1 < args.Length ? args[reportIndex + 1] : null;

		if ( !Directory.Exists( Path.Combine( folder, "assets" ) ) || !Directory.Exists( Path.Combine( folder, "core" ) ) )
		{
			Console.Error.WriteLine( $"{folder} is not an exported game: it has no assets/ and core/" );
			return 1;
		}

		var report = new JsonObject();
		try
		{
			var time = Stopwatch.StartNew();
			report["runtime"] = RuntimeFiles.Place( folder, server );
			report["runtimeSeconds"] = Math.Round( time.Elapsed.TotalSeconds, 1 );

			time.Restart();
			report["import"] = Assets.Prepare( folder, keepSources, server );
			report["importSeconds"] = Math.Round( time.Elapsed.TotalSeconds, 1 );

			// Last, once everything the export carries is in it
			report["notices"] = Notices.Place( folder, Environment.CurrentDirectory );
			return 0;
		}
		catch ( Exception e )
		{
			Console.Error.WriteLine( $"export preparation failed: {e}" );
			report["error"] = e.Message;
			return 1;
		}
		finally
		{
			if ( reportFile is not null ) File.WriteAllText( reportFile, report.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
		}
	}
}

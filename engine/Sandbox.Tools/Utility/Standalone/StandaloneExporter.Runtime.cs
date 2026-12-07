using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Editor;

partial class StandaloneExporter
{
	// It imports every model, material and texture the game ships
	static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes( 90 );

	// Inside bin, which a player has no reason to open
	internal const string LegalNoticesPath = "bin/thirdpartylegalnotices";

	// A process of its own, so the import's work and memory leave the editor
	private async Task PrepareRuntime()
	{
		var engineDir = Environment.CurrentDirectory;
		var tool = Path.Combine( engineDir, "bin", "managed", OperatingSystem.IsWindows() ? "frtbox-export.exe" : "frtbox-export" );
		if ( !File.Exists( tool ) )
			throw new FileNotFoundException( $"No export tool at {tool} - build Sandbox-Engine.slnx (it's the FrtboxExport project's output)" );

		var report = Path.Combine( Path.GetTempPath(), $"frtbox-export-{Guid.NewGuid():N}.json" );
		var start = new ProcessStartInfo( tool )
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = engineDir,
		};
		start.ArgumentList.Add( "prepare" );
		start.ArgumentList.Add( _exportConfig.TargetDir );
		start.ArgumentList.Add( "--report" );
		start.ArgumentList.Add( report );
		if ( _exportConfig.IncludeSourceArt ) start.ArgumentList.Add( "--keep-sources" );
		if ( _exportConfig.DedicatedServer ) start.ArgumentList.Add( "--server" );
		start.Environment["FRTBOX_NO_USER_STATE"] = "1";

		using var process = new Process { StartInfo = start };
		process.OutputDataReceived += ( _, e ) => { if ( e.Data is not null ) Logger.Info( $"[Import] {e.Data}" ); };
		process.ErrorDataReceived += ( _, e ) => { if ( e.Data is not null ) Logger.Warning( $"[Import] {e.Data}" ); };
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();

		try
		{
			using var timeout = new CancellationTokenSource( PrepareTimeout );
			try
			{
				await process.WaitForExitAsync( timeout.Token );
			}
			catch ( OperationCanceledException )
			{
				process.Kill( entireProcessTree: true );
				throw new TimeoutException( $"Importing the game's assets took longer than {PrepareTimeout.TotalMinutes} minutes" );
			}

			if ( process.ExitCode != 0 )
				throw new Exception( $"Importing the game's assets failed (frtbox-export exited with {process.ExitCode}, the log above says why)" );

			if ( File.Exists( report ) ) Logger.Info( $"Import report: {File.ReadAllText( report )}" );
		}
		finally
		{
			try { File.Delete( report ); } catch ( IOException ) { }
		}
	}
}

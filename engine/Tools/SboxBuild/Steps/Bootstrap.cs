using static Facepunch.Constants;

namespace Facepunch.Steps;

internal static class Bootstrap
{
	internal static ExitCode Run( bool verbose = false )
	{
		if ( !File.Exists( Path.Combine( "engine", "Tools", "SboxBuild", "SboxBuild.csproj" ) ) )
		{
			Log.Error( "Run bootstrap from the repository root." );
			return ExitCode.Failure;
		}

		var rerun = OperatingSystem.IsWindows() ? "Setup.bat" : "./Setup.sh";
		var stages = Build.GetStages().Select( stage => (Row: new BuildDisplay.StageRow( stage.Name ), stage.Run) ).ToList();
		stages.Add( (new BuildDisplay.StageRow( "Shaders" ), new BuildShaders().Run) );
		try
		{
			Log.StartBootstrap( verbose );
			Log.Record( $"Bootstrap started in {Directory.GetCurrentDirectory()} (verbose: {verbose})" );
			string failedStage = null;

			var content = new BuildDisplay.StageRow( "Content" );
			if ( Backend.CompilesContent ) content.Children = [.. BuildContent.DiscoverRootRows( "game" )];
			stages.Add( (content, () => Backend.BuildContent()) );

			var result = BuildDisplay.Run( "f&rtbox / bootstrap", () =>
			{
				for ( var i = 0; i < stages.Count; i++ )
				{
					var stage = stages[i];
					Log.ClearTail();
					BuildDisplay.StartStage( i );
					var stageResult = ExitCode.Failure;
					try
					{
						stageResult = stage.Run();
					}
					catch ( Exception ex )
					{
						Log.Error( ex.ToString() );
					}
					BuildDisplay.FinishStage( stageResult );
					if ( stageResult != ExitCode.Success )
					{
						Log.CaptureFailure();
						failedStage = stage.Row.Label;
						return stageResult;
					}
				}

				return ExitCode.Success;
			}, [.. stages.Select( stage => stage.Row )] );

			if ( result != ExitCode.Success )
			{
				Log.Error( failedStage == null ? "Bootstrap failed while reporting build progress." : $"Bootstrap failed: {failedStage}." );
				Log.Error( $"Fix the error and rerun {rerun}. For full output, run {rerun} --verbose." );
				return result;
			}

			Log.WriteConsole( Backend.CompilesContent
				? $"Bootstrap completed. Launch {Path.Combine( "game", "frtbox-dev" + (OperatingSystem.IsWindows() ? ".exe" : "") )}."
				: $"Bootstrap completed: managed code built. Content was skipped: {Backend.NoContentCompile}.", "" );
			return ExitCode.Success;
		}
		catch ( Exception ex )
		{
			Log.Error( $"Bootstrap failed: {ex}" );
			Log.Error( $"Fix the error and rerun {rerun} --verbose for full output." );
			return ExitCode.Failure;
		}
		finally
		{
			Log.FinishBootstrap();
		}
	}
}

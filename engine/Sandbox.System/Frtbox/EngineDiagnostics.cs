namespace Frtbox;

// Engine-internal diagnostics go to the log file and standard output but not the log's listeners, so a game developer's console shows their game.
public static class EngineDiagnostics
{
	public const string Variable = "FRTBOX_ENGINE_DIAGNOSTICS";

	public static bool Shown { get; set; } = Environment.GetEnvironmentVariable( Variable ) == "1";

	public static void Info( Sandbox.Diagnostics.Logger logger, string message ) => Write( logger, NLog.LogLevel.Info, message );

	public static void Warning( Sandbox.Diagnostics.Logger logger, string message ) => Write( logger, NLog.LogLevel.Warn, message );

	static void Write( Sandbox.Diagnostics.Logger logger, NLog.LogLevel level, string message )
	{
		if ( Shown )
		{
			if ( level == NLog.LogLevel.Warn ) logger.Warning( $"{message}" );
			else logger.Info( $"{message}" );
			return;
		}

		// The file, standard output and debugger targets, whatever the verbosity rules say: these are always on record
		Sandbox.Diagnostics.Logging.InitializeConfig();
		NLog.LogManager.GetLogger( logger.Name ).Log( NLog.LogEventInfo.Create( level, logger.Name, message ) );
	}
}

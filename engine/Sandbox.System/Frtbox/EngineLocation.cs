using System.IO;

namespace Frtbox;

// The code's own location comes first: FRTBOX_ENGINE is inherited and may name another checkout. FACEPUNCH_ENGINE is s&box's user-level variable and never read.
internal static class EngineLocation
{
	public const string Variable = "FRTBOX_ENGINE";
	public const string UpstreamVariable = "FACEPUNCH_ENGINE";

	static readonly string Marker = Path.Combine( "bin", "managed", "Frtbox.Backend.dll" );

	public static string Find() => Find( Environment.GetEnvironmentVariable, AppContext.BaseDirectory, File.Exists );

	// Logging and the backend's module search use this, not Find(): a process nothing named the engine for (a unit test tier) stays beside itself
	public static string InProcess() => NonEmpty( Environment.GetEnvironmentVariable( Variable ) );

	internal static string Find( Func<string, EnvironmentVariableTarget, string> variable, string codeFolder, Func<string, bool> fileExists )
	{
		return Around( codeFolder, fileExists )
			?? NonEmpty( variable( Variable, EnvironmentVariableTarget.Process ) )
			?? (OperatingSystem.IsWindows() ? NonEmpty( variable( Variable, EnvironmentVariableTarget.User ) ) : null);
	}

	internal static string Around( string folder, Func<string, bool> fileExists )
	{
		for ( var dir = NonEmpty( folder ) is null ? null : Path.TrimEndingDirectorySeparator( Path.GetFullPath( folder ) ); dir is not null; dir = Path.GetDirectoryName( dir ) )
		{
			if ( fileExists( Path.Combine( dir, Marker ) ) ) return dir;

			var game = Path.Combine( dir, "game" );
			if ( fileExists( Path.Combine( game, Marker ) ) ) return game;
		}

		return null;
	}

	// For hosts that run upstream code reading FACEPUNCH_ENGINE, so nothing acts on a value inherited from the user level
	public static string Adopt() => Adopt( Environment.GetEnvironmentVariable, AppContext.BaseDirectory, File.Exists, ( name, value ) => Environment.SetEnvironmentVariable( name, value ) );

	internal static string Adopt( Func<string, EnvironmentVariableTarget, string> variable, string codeFolder, Func<string, bool> fileExists, Action<string, string> setInProcess )
	{
		var engine = Find( variable, codeFolder, fileExists );
		setInProcess( UpstreamVariable, engine );
		setInProcess( Variable, engine );
		return engine;
	}

	static string NonEmpty( string value ) => string.IsNullOrWhiteSpace( value ) ? null : value;
}

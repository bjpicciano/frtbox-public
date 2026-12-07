using System;

namespace Frtbox;

// The one user-level write a launcher makes, so tools started outside the engine can find it; s&box's FACEPUNCH_ENGINE is never written beyond this process.
internal static class EngineVariable
{
	const string Name = "FRTBOX_ENGINE";

	public static void Update( string gamePath )
	{
		if ( !OperatingSystem.IsWindows() )
			return;

		Update( gamePath, Environment.GetEnvironmentVariable, name => Environment.GetEnvironmentVariable( name, EnvironmentVariableTarget.User ),
			( name, value ) => Environment.SetEnvironmentVariable( name, value, EnvironmentVariableTarget.User ), Console.Error.WriteLine );
	}

	internal static void Update( string gamePath, Func<string, string> processEnvironment, Func<string, string> readUser, Action<string, string> writeUser, Action<string> log )
	{
		if ( !UserState.Allows( $"the user-level {Name}", log, processEnvironment ) )
			return;

		try
		{
			if ( readUser( Name ) != gamePath )
				writeUser( Name, gamePath );
		}
		catch ( Exception e )
		{
			log( $"Failed to update {Name}: {e}" );
		}
	}
}

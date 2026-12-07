using System;

namespace Frtbox.Forwarder;

internal static class CommandLine
{
	// The program name ends as CommandLineToArgvW ends it; a process started without a command line gets its unquoted path, which may hold spaces.
	internal static string Arguments( string commandLine, string programPath )
	{
		commandLine = commandLine.TrimStart( ' ', '\t' );

		if ( !string.IsNullOrEmpty( programPath ) && commandLine.StartsWith( programPath, StringComparison.OrdinalIgnoreCase )
			&& (commandLine.Length == programPath.Length || commandLine[programPath.Length] is ' ' or '\t') )
			return commandLine[programPath.Length..];

		int end;
		if ( commandLine.StartsWith( '"' ) )
		{
			end = commandLine.IndexOf( '"', 1 );
			end = end < 0 ? commandLine.Length : end + 1;
		}
		else
		{
			end = commandLine.IndexOfAny( [' ', '\t'] );
			if ( end < 0 ) end = commandLine.Length;
		}

		return commandLine[end..];
	}
}

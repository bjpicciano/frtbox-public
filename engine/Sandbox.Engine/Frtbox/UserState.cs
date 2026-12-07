using System;
using System.Collections.Generic;

namespace Frtbox;

// Writes of user-level state are skipped under FRTBOX_NO_USER_STATE=1 or editor automation, for machines with a real s&box install. The CLI compiles this file in as well.
internal static class UserState
{
	public const string Variable = "FRTBOX_NO_USER_STATE";

	public const string AutomationVariable = "FRTBOX_EDITOR_AUTOMATION";

	static readonly HashSet<string> reported = [];

	public static bool Allows( string what, Action<string> log, Func<string, string> environment = null )
	{
		environment ??= Environment.GetEnvironmentVariable;
		var off = environment( Variable ) == "1" ? Variable : environment( AutomationVariable ) == "1" ? AutomationVariable : null;
		if ( off is null )
			return true;

		bool first;
		lock ( reported ) first = reported.Add( what );
		if ( first )
			log?.Invoke( $"Skipped {what}: {off} is set" );

		return false;
	}

	public static string DataFolder( string name, Action<string> log, bool transient = false, Func<string, string> environment = null )
	{
		var root = !transient && Allows( $"%LOCALAPPDATA%/frtbox/{name} (using the temp folder)", log, environment )
			? Environment.GetFolderPath( Environment.SpecialFolder.LocalApplicationData )
			: System.IO.Path.GetTempPath();

		return System.IO.Path.Combine( root, "frtbox", name );
	}
}

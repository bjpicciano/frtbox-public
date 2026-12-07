using Microsoft.Win32;
using System;
using System.IO;

namespace Frtbox;

// An s&box install registers Sandbox.ProjectFile for .sbproj, so ours is a ProgId of its own that takes the default only when it can see it's ours to take.
internal static class ShellIntegration
{
	public const string ProgId = "Frtbox.ProjectFile";

	public static bool MayAssociate( Func<string, string> environment = null ) =>
		UserState.Allows( "the .sbproj file association", x => Log.Info( x ), environment );

	public static bool MayUpdateJumpList( Func<string, string> environment = null ) =>
		UserState.Allows( "the taskbar jump list", x => Log.Info( x ), environment );

	public static void Offer( RegistryKey userExtension, string gameFolder )
	{
		userExtension.CreateSubKey( "OpenWithProgids" ).SetValue( ProgId, "" );

		using var merged = Registry.ClassesRoot.OpenSubKey( ".sbproj" );
		var current = merged?.GetValue( "", null, RegistryValueOptions.DoNotExpandEnvironmentNames ) as string;
		if ( MayClaim( current, OpenCommand, gameFolder, File.Exists ) )
			userExtension.SetValue( "", ProgId );
	}

	// Sandbox.ProjectFile run from our game folder is ours from earlier builds; whatever can't be verified as ours stays (a drive not mounted, %VARIABLES% that Explorer expands differently).
	internal static bool MayClaim( string current, Func<string, string> openCommand, string gameFolder, Func<string, bool> fileExists )
	{
		if ( string.IsNullOrWhiteSpace( current ) || current == ProgId )
			return true;

		var program = Program( openCommand( current ) );
		return program is not null && !program.Contains( '%' ) && Path.IsPathFullyQualified( program )
			&& IsInside( program, gameFolder ) && fileExists( program );
	}

	internal static string Program( string command )
	{
		if ( string.IsNullOrWhiteSpace( command ) )
			return null;

		command = command.Trim();
		if ( command.StartsWith( '"' ) )
		{
			var end = command.IndexOf( '"', 1 );
			return end > 1 ? command[1..end] : null;
		}

		var exe = command.IndexOf( ".exe", StringComparison.OrdinalIgnoreCase );
		return exe > 0 ? command[..(exe + 4)] : command.Split( ' ' )[0];
	}

	static bool IsInside( string path, string root )
	{
		if ( string.IsNullOrWhiteSpace( root ) )
			return false;

		try
		{
			var folder = Path.TrimEndingDirectorySeparator( Path.GetFullPath( root ) ) + Path.DirectorySeparatorChar;
			return Path.GetFullPath( path ).StartsWith( folder, StringComparison.OrdinalIgnoreCase );
		}
		catch ( Exception e ) when ( e is ArgumentException or NotSupportedException or PathTooLongException )
		{
			return false;
		}
	}

	// As stored: a REG_EXPAND_SZ value keeps its %VARIABLES%, which our process would expand differently from Explorer
	static string OpenCommand( string progId )
	{
		using var key = Registry.ClassesRoot.OpenSubKey( $@"{progId}\shell\open\command" );
		return key?.GetValue( "", null, RegistryValueOptions.DoNotExpandEnvironmentNames ) as string;
	}
}

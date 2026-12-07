#if FRTBOX_NO_USER_STATE
using System;
using System.Runtime.CompilerServices;

namespace Frtbox;

// A developer tool (see engine/Launcher/Directory.Build.props): nothing it does is worth keeping for the user.
internal static class DeveloperTool
{
	// Before Main, so nothing reads the variable ahead of it
	[ModuleInitializer]
	internal static void LeaveNoUserState() => Environment.SetEnvironmentVariable( "FRTBOX_NO_USER_STATE", "1" );
}
#endif

using System.Runtime.CompilerServices;
using Frtbox.ActionGraphs;

namespace Sandbox.Diagnostics;

// The ActionGraph stand-in sits below this assembly and can't log here itself.
internal static class ActionGraphSupportLog
{
	private static Logger _log;

#pragma warning disable CA2255 // Hooking up before any scene or resource is read is the point.
	[ModuleInitializer]
#pragma warning restore CA2255
	internal static void Initialize()
	{
		ActionGraphSupport.Warning += message => (_log ??= new Logger( "ActionGraph" )).Warning( $"{message}" );
	}
}

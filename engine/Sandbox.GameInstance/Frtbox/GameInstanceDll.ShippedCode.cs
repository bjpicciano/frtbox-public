using System.Reflection;
using System.Runtime.Loader;

namespace Sandbox;

internal partial class GameInstanceDll
{
	// s&box's own .NET build keeps code that passed the access check from corrupting the engine's memory, and the stock runtime has none of its hooks. So an export builds none of a host's code, which could be anything: it runs what it shipped with and leaves a host whose code differs. A client run from the project's source (+game with its .sbproj, the editor's own instances) builds it as upstream does, because a developer's session relies on the host's hotloaded code reaching it.
	static readonly bool runtimeSandboxesGameCode = typeof( AssemblyLoadContext ).GetMethod( "MarkSandboxed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic ) is not null;

	bool RefuseHostCode()
	{
		if ( !Application.IsStandalone || runtimeSandboxesGameCode ) return false;

		Disconnect( "The server runs different game code." );
		return true;
	}
}

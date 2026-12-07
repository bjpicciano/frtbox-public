using System.Runtime.CompilerServices;

namespace Frtbox;

internal static class SteamAppId
{
#pragma warning disable CA2255 // Upstream's default is Facepunch's own app, never ours to run as: Valve's public test app until a game's manifest names its own.
	[ModuleInitializer]
#pragma warning restore CA2255
	internal static void Apply() => Sandbox.Application.AppId = 480;
}

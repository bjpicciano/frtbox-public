namespace Sandbox;

// Not a doc comment: the editor shows the type's description from its upstream part.
public static partial class Networking
{
	// Each ping update reaches every player, a cost that grows with the square of the player count
	[ConVar( "net_share_pings", ConVarFlags.Protected, Help = "Send every connection's ping to every connection. Off: the host keeps pings to itself, and Connection.Ping reads 0 in players' games." )]
	internal static bool SharePings { get; set; } = true;
}

namespace Frtbox.Test.Steam;

[TestClass]
public class SteamApiTests
{
	[TestMethod, Timeout( 120_000 )]
	public void ClientInitAndIdentity()
	{
		SteamGate.Require();

		using var peer = PeerProcess.Start( "identity", "identity" );
		var steamId = ulong.Parse( peer.WaitFor( "steamid", 60 ) ?? "0" );
		Assert.AreNotEqual( 0ul, steamId, peer.Output );
		Assert.AreEqual( "True", peer.WaitFor( "loggedon", 10 ), "Steam user not logged on" );
		Assert.AreEqual( "480", peer.WaitFor( "appid", 10 ), "The development app id is 480" );
		Assert.AreEqual( $"steamid:{steamId}", peer.WaitFor( "identity", 10 ) );
		Assert.IsTrue( int.Parse( peer.WaitFor( "ticket", 10 ) ?? "0" ) > 0, "No auth session ticket" );
		Assert.IsTrue( peer.WaitForExit( 30 ) );
		Assert.AreEqual( 0, peer.ExitCode, peer.Output );
	}

	[TestMethod, Timeout( 180_000 )]
	public void SocketsOverLocalhostIp()
	{
		SteamGate.Require();

		var port = PeerProcess.FreeUdpPort();
		using var server = PeerProcess.Start( "server", "sockets-server", port.ToString() );
		Assert.IsNotNull( server.WaitFor( "listening", 60 ), $"Server never listened: {server.Output}" );

		using var client = PeerProcess.Start( "client", "sockets-client", $"127.0.0.1:{port}" );
		Assert.AreEqual( "5", client.WaitFor( "pongs", 90 ), $"{client.Output}\n{server.Output}" );
		Assert.AreEqual( "5", server.WaitFor( "pongs", 30 ), server.Output );
		Assert.IsTrue( server.WaitForExit( 30 ) && client.WaitForExit( 30 ) );
		Assert.AreEqual( 0, server.ExitCode, server.Output );
		Assert.AreEqual( 0, client.ExitCode, client.Output );
	}
}

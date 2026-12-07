using System.Text.Json.Nodes;

namespace Frtbox.Test.Client;

sealed class NetProject : IDisposable
{
	readonly string root;
	int copies;

	NetProject( string root ) => this.root = root;

	public static NetProject Create()
	{
		var template = Path.Combine( Client.GameFolder ?? "", "templates", "game.minimal" );
		if ( !Directory.Exists( template ) ) Assert.Inconclusive( $"{template} isn't there" );
		return new NetProject( Path.Combine( Path.GetTempPath(), "frtbox-client-tests", Guid.NewGuid().ToString( "N" ) ) );
	}

	public string Copy()
	{
		var template = Path.Combine( Client.GameFolder ?? "", "templates", "game.minimal" );
		var folder = Path.Combine( root, $"copy-{++copies}" );
		foreach ( var file in Directory.EnumerateFiles( template, "*", SearchOption.AllDirectories ) )
		{
			var target = Path.Combine( folder, Path.GetRelativePath( template, file ) );
			Directory.CreateDirectory( Path.GetDirectoryName( target ) );
			File.Copy( file, target );
		}

		var placeholder = Path.Combine( folder, "$ident.sbproj" );
		var project = Path.Combine( folder, "nettest.sbproj" );
		File.WriteAllText( project, File.ReadAllText( placeholder ).Replace( "\"game.minimal\"", "\"nettest\"" ) );
		File.Delete( placeholder );

		var scenePath = Path.Combine( folder, "Assets", "scenes", "minimal.scene" );
		var scene = JsonNode.Parse( File.ReadAllText( scenePath ) );
		scene["GameObjects"].AsArray().Add( new JsonObject
		{
			["__guid"] = "6d1c2a7e-0b1f-4c51-9a52-3f0d6c1e7a03",
			["Flags"] = 0,
			["Name"] = "Probe",
			["Enabled"] = true,
			["NetworkMode"] = 1,
			["Components"] = new JsonArray( new JsonObject { ["__type"] = "NetProbe", ["__guid"] = "6d1c2a7e-0b1f-4c51-9a52-3f0d6c1e7a04" } ),
		} );
		File.WriteAllText( scenePath, scene.ToJsonString() );

		File.WriteAllText( Path.Combine( folder, "Code", "NetProbe.cs" ), Probe );
		return project;
	}

	const string Probe = """
		using Sandbox;

		public sealed class NetProbe : Component, Component.INetworkListener
		{
			[Sync] public int Count { get; set; }

			static bool started;
			int seen = -1;
			int changes;
			bool left;
			RealTimeSince last;

			protected override void OnStart()
			{
				if ( started || Networking.IsActive ) return;
				started = true;

				// The server (or the editor, playing it) makes the session; a client joins it, as the game's own code does
				if ( Application.IsDedicatedServer || Application.IsEditor ) Networking.CreateLobby( new() );
				else Networking.Connect( "local" );
			}

			protected override void OnUpdate()
			{
				if ( left || !Networking.IsActive ) return;

				if ( Networking.IsHost )
				{
					if ( last < 0.25f ) return;
					last = 0;
					Count++;
					if ( Count % 20 == 0 ) Log.Info( $"netprobe host count {Count} connections {Connection.All.Count}" );
					return;
				}

				if ( Count == seen ) return;
				Log.Info( $"netprobe client count {Count}" );
				seen = Count;

				if ( ++changes == 40 )
				{
					left = true;
					Log.Info( "netprobe client leaving" );
					Networking.Disconnect();
				}
			}

			public void OnActive( Connection channel ) => Log.Info( $"netprobe joined {channel.Id}" );

			public void OnDisconnected( Connection channel ) => Log.Info( $"netprobe left {channel.Id}" );
		}
		""";

	public void Dispose()
	{
		try { Directory.Delete( root, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
	}
}

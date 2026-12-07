using System.Diagnostics;

namespace Frtbox.Test.Client;

[TestClass]
public class MultiplayerTests
{
	[TestMethod, Timeout( 420_000 )]
	public void ClientJoinsDedicatedServer()
	{
		using var project = NetProject.Create();
		var port = GameProcess.FreeTcpPort();
		using var server = GameProcess.Server( project.Copy(), port );
		Assert.IsNotNull( server.WaitFor( "Server started for this machine only", 150 ), server.Output );
		Assert.AreEqual( 0, server.All( "Rendering on Borealis" ).Count, $"The server renders\n{server.Output}" );

		using var client = GameProcess.Player( "client", project.Copy(), port );
		string Everything() => $"{server.Output}\n{client.Output}";
		Assert.IsNotNull( client.WaitFor( "netprobe client count", 240 ), $"No synced state reached the client\n{Everything()}" );
		Assert.IsNotNull( client.WaitFor( "netprobe client leaving", 60 ), Everything() );
		Assert.IsNotNull( server.WaitFor( "netprobe joined", 30 ), Everything() );
		Assert.IsNotNull( server.WaitFor( "netprobe left", 30 ), Everything() );
		Assert.IsFalse( server.Process.HasExited, Everything() );
	}

	[TestMethod, Timeout( 1_200_000 )]
	public void LocalInstancesJoinTheEditorsSession()
	{
		var exe = Path.Combine( Client.GameFolder ?? "", OperatingSystem.IsWindows() ? "frtbox-dev.exe" : "frtbox-dev" );
		BuildOutput.Require( exe );
		if ( OperatingSystem.IsWindows() ) BuildOutput.Require( Path.Combine( Client.GameFolder, "bin", "win64", "toolframework2.dll" ), "The editor's Qt glue isn't installed (SboxBuild build installs it)" );

		using var project = NetProject.Create();
		var copy = project.Copy();
		var port = GameProcess.FreeTcpPort();
		using var editor = GameProcess.Other( "editor", exe, Client.GameFolder, new Dictionary<string, string>
		{
			["FRTBOX_EDITOR_AUTOMATION"] = "1",
			["QT_QPA_PLATFORM"] = "offscreen",
			["FRTBOX_NO_USER_STATE"] = "1",
			["FRTBOX_STEAM"] = "0",
			["FRTBOX_AUDIO_DEVICE"] = "null",
			["VK_LOADER_LAYERS_DISABLE"] = "~implicit~",
			["FRTBOX_ENGINE"] = Client.GameFolder,
		}, "-project", copy, "-nosteam", "+net_local_port", port.ToString() );
		var instances = new List<int>();
		try
		{
			var ready = editor.WaitForScript( "return Editor.SceneEditorSession.Active?.Scene is not null ? \"ready\" : \"starting\";", x => x == "ready", TimeSpan.FromMinutes( 12 ) );
			Assert.AreEqual( "ready", ready, $"The editor never opened the scene ({editor.LastError})\n{editor.Output}" );
			PipelineCaches.Claim( copy, editor.RunScript( PipelineCaches.FolderScript, out _ ) );

			Assert.AreEqual( "asked", editor.RunScript( "Editor.EditorScene.Play( Editor.SceneEditorSession.Active ); return \"asked\";", out var error ), error );
			const string Hosting = "return Sandbox.Game.IsPlaying && Networking.IsActive && Networking.IsHost ? \"hosting\" : \"not yet\";";
			Assert.AreEqual( "hosting", editor.WaitForScript( Hosting, x => x == "hosting", TimeSpan.FromMinutes( 3 ) ), $"The editor didn't host ({editor.LastError})\n{editor.Output}" );

			for ( int i = 0; i < 2; i++ )
			{
				var spawned = editor.RunScript( "return Editor.LocalInstances.Spawn( false ).ToString();", out error );
				Assert.IsTrue( int.TryParse( spawned, out var pid ), $"Spawn: {spawned} {error}" );
				instances.Add( pid );
			}

			const string Active = "return Connection.All.Count( c => c.IsActive ).ToString();";
			var joined = editor.WaitForScript( Active, x => x == "3", TimeSpan.FromMinutes( 6 ) );
			Assert.AreEqual( "3", joined, $"Both instances didn't join ({editor.LastError})\n{editor.Output}" );

			Assert.AreEqual( "1", editor.WaitForScript( Active, x => x == "1", TimeSpan.FromMinutes( 3 ) ), $"The instances didn't leave ({editor.LastError})\n{editor.Output}" );
			Assert.AreEqual( "hosting", editor.RunScript( Hosting, out error ), $"The editor stopped hosting when the instances left ({error})" );
		}
		finally
		{
			foreach ( var pid in instances )
			{
				try { using var p = Process.GetProcessById( pid ); p.Kill( entireProcessTree: true ); }
				catch ( Exception e ) when ( e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception ) { }
			}
		}
	}
}

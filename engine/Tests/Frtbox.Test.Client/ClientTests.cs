namespace Frtbox.Test.Client;

[TestClass]
public class ClientTests
{
	[TestMethod, TestCategory( "HardRule" ), Timeout( 300_000 )]
	public void TemplateDrawsFromSourceOnly()
	{
		CompiledFileDecoys decoys = null;
		using var game = PrivateGameFolder.Of( Client.GameFolder );
		try
		{
			using var client = Client.Run( "game.minimal", 60, TimeSpan.FromSeconds( 180 ), prepare: folder => decoys = CompiledFileDecoys.Around( folder, game.Path ), game: game.Path );
			Assert.IsTrue( File.Exists( client.Capture ), $"No frame was captured:\n{client.Output}" );
			var (width, height, _) = ExportedGame.ReadPng( File.ReadAllBytes( client.Capture ) );
			Assert.IsTrue( width > 0 && height > 0, $"The window's image is {width}x{height}" );
			Assert.IsTrue( decoys.Watched.Count >= 5, $"decoys: {string.Join( ", ", decoys.Watched )}" );
			Assert.AreEqual( 0, decoys.Opened.Count, $"compiled files opened:\n{string.Join( "\n", decoys.Opened )}" );
		}
		finally
		{
			decoys?.Dispose();
		}
	}

	// What every agent and test runs is a client nobody answers, so a game that can't load has to end it
	[TestMethod, Timeout( 300_000 )]
	public void AClientWhoseGameCannotLoadSaysWhyAndQuits()
	{
		using var client = Client.Run( "game.minimal", int.MaxValue, TimeSpan.FromSeconds( 180 ), configure: info => info.ArgumentList.Add( "-logconsole" ), prepare: folder => File.WriteAllText( Path.Combine( folder, "Assets", "scenes", "minimal.scene" ), "{ not a scene" ) );
		Assert.AreEqual( 1, client.ExitCode, $"The client didn't quit with exit code 1:\n{client.Output}" );
		StringAssert.Contains( client.Output, "Failed to load startup scene" );
	}
}

namespace SceneTests.Components;

[TestClass]
public class EnvmapBakeStandInTests
{
	/// <summary>
	/// A baked probe whose bake isn't here captures in its place, each capture taking one of its bounces as a realtime probe's does.
	/// </summary>
	[TestMethod]
	public void ABakedProbeWithoutItsBakeCaptures()
	{
		TestGraphics.Require();
		var scene = new Scene();
		using var sceneScope = scene.Push();
		try
		{
			var probe = scene.CreateObject().Components.Create<EnvmapProbe>();
			probe.MultiBounce = true;
			Assert.IsTrue( probe.CapturesInPlaceOfBake );
			for ( var i = 0; i < 5 && probe.IsReadyToUpdate(); i++ ) probe.RenderCubemap();
			Assert.IsFalse( probe.IsReadyToUpdate(), "its captures ran" );
		}
		finally
		{
			scene.Destroy();
		}
	}
}

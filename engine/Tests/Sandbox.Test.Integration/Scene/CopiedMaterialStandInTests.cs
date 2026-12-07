namespace SceneTests;

// Upstream's CopiedMaterialTests compares the copy with native's recording of Facepunch's human, which isn't here (it is listed in ExpectedFailures); this compares it with the renderer's own object on the stand-in.
[TestClass]
public class CopiedMaterialStandInTests
{
	[TestMethod]
	public void PerIndexOverridesReachTheCopysDraws()
	{
		var scene = new Scene();
		using var sceneScope = scene.Push();

		var renderer = scene.CreateObject().Components.Create<ModelRenderer>();
		renderer.Model = Model.Load( "models/citizen_human/human.vmdl" );
		renderer.Materials.SetOverride( 0, Material.Load( "materials/dev/debug_ghost_translucent.vmat" ) );

		var copy = new SceneModel( scene.SceneWorld, renderer.Model, Transform.Zero );
		try
		{
			renderer.CopyMaterialsTo( copy );

			var own = new System.Collections.Generic.List<SceneObjectDraw>();
			var copied = new System.Collections.Generic.List<SceneObjectDraw>();
			renderer.SceneObject.GetDraws( own );
			copy.GetDraws( copied );
			Assert.AreEqual( NativeGolden.Draws( own ), NativeGolden.Draws( copied ) );
			Assert.AreSame( Material.Load( "materials/dev/debug_ghost_translucent.vmat" ), copied[0].Material );
			Assert.AreEqual( renderer.SceneObject.CurrentFlags, copy.CurrentFlags );
		}
		finally
		{
			copy.Delete();
		}
	}
}

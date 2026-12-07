using System;
using System.IO;
using static Editor.ProjectPublisher.PackageManifest;

[TestClass]
public class SceneCompanionFilesTests
{
	[TestMethod]
	public void ScenesShipTheirCompanionData()
	{
		var root = Directory.CreateTempSubdirectory( "frtbox-companion-" ).FullName;
		try
		{
			var scene = Path.Combine( root, "scenes", "city one.scene" );
			Directory.CreateDirectory( Path.Combine( root, "scenes", "city one_scene_data", "navmesh" ) );
			File.WriteAllText( scene, "{}" );
			File.WriteAllText( scene + "_d", "blob" );
			File.WriteAllText( Path.Combine( root, "scenes", "city one_scene_data", "navmesh", "baked.navdata" ), "nav" );
			File.WriteAllText( Path.Combine( root, "scenes", "city one_scene_data", "lightmap.vtex_c" ), "compiled" );
			var files = CompanionFiles( scene, "scenes/city one.scene" ).Select( x => x.Relative ).ToArray();
			CollectionAssert.AreEquivalent( new[] { "scenes/city one.scene_d", "scenes/city one_scene_data/navmesh/baked.navdata" }, files );

			var renamed = Path.Combine( root, "scenes", "city two.scene" );
			File.WriteAllText( renamed, "{ \"NavMesh\": { \"BakedDataPath\": \"scenes/city one_scene_data/navmesh/baked.navdata\" } }" );
			CollectionAssert.AreEqual( new[] { "scenes/city one_scene_data/navmesh/baked.navdata" }, CompanionFiles( renamed, "scenes/city two.scene" ).Select( x => x.Relative ).ToArray() );
		}
		finally { Directory.Delete( root, true ); }
	}
}

namespace TextureTests;

[TestClass]
public class EmbeddedTextureTests
{
	// The s&box editor saves a generated texture beside the compiled file it cached, and upstream's assets carry that name
	[TestMethod]
	public void CachedFileThatIsNotThereIsMadeFromItsData()
	{
		if ( !Graphics.IsAvailable )
			Missing.Gpu( "Requires SBOX_TEST_GRAPHICS=1." );

		var texture = Json.Deserialize<Texture>( """{ "$compiler": "texture", "$source": "color", "data": { "Color": "0,0,1,1" }, "compiled": "textures/generated/color/0123456789abcdef.vtex" }""" );

		Assert.IsNotNull( texture );
		Assert.IsFalse( texture.IsError );
		Assert.AreEqual( new Color32( 0, 0, 255, 255 ), texture.GetPixels()[0] );
	}
}

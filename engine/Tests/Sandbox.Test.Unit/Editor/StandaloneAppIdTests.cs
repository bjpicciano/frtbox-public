using System;
using System.Threading.Tasks;
using Editor;

namespace EditorTests;

// 590830 is s&box's own app id: an exported game would never run as it
[TestClass]
public class StandaloneAppIdTests
{
	[TestMethod]
	public async Task TheReservedAppIdIsRefusedBeforeAnythingIsExported()
	{
		var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>( () => StandaloneExporter.FromConfig( new ExportConfig { AppId = 590830 } ) );
		StringAssert.Contains( error.Message, "590830" );
		StringAssert.Contains( error.Message, "0 for a game that isn't on Steam" );
	}

	[TestMethod]
	public void AnyOtherAppIdIsTheGamesOwn()
	{
		StandaloneExporter.CheckAppId( 0 );
		StandaloneExporter.CheckAppId( 480 );
		StandaloneExporter.CheckAppId( 1234560 );
	}
}

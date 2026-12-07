using Frtbox.Backend.Steam;

namespace Frtbox.Test.Steam;

[TestClass, TestCategory( "HardRule" )]
public class PolicyTests
{
	static readonly string[] NoArgs = ["game.exe"];

	[TestMethod]
	public void SteamIsOffUnlessAskedOrAShippedGame()
	{
		Assert.AreEqual( SteamPolicy.HowToTurnOn, SteamPolicy.WhyOff( null, NoArgs, shippedGame: false ), "the dev client, the editor, servers, tools and tests" );
		Assert.AreEqual( SteamPolicy.HowToTurnOn, SteamPolicy.WhyOff( "", NoArgs, shippedGame: false ) );
		Assert.IsNull( SteamPolicy.WhyOff( "1", NoArgs, shippedGame: false ) );
		Assert.IsNull( SteamPolicy.WhyOff( null, NoArgs, shippedGame: true ) );

		Assert.AreEqual( "FRTBOX_STEAM=0", SteamPolicy.WhyOff( "0", NoArgs, shippedGame: true ) );
		Assert.AreEqual( "-nosteam", SteamPolicy.WhyOff( "1", ["game.exe", "-nosteam"], shippedGame: true ) );
		Assert.IsFalse( SteamPolicy.SteamLayersAllowed( null, shippedGame: false ), "Steam's Vulkan layers would write into Steam's install" );
	}
}

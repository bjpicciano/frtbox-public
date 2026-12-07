using System.Collections.Generic;

namespace HotloadTests;

[TestClass]
public class NonSwappedCollectionTest : HotloadFixtureTestBase
{
	private static class StructValueRoots
	{
		public static readonly Dictionary<int, KeyValuePair<object, int>> Dictionary = new();
	}

	/// <summary>
	/// A dictionary's struct value comes back from its upgrade in the same box, so the swapped instance in it is only written back by refilling the dictionary.
	/// </summary>
	[TestMethod]
	public async Task StructValueInNonSwappedDictionary()
	{
		using var fixture = await CreateFixtureAsync(
			"""
			public class StructValueInNonSwappedDictionary : IHotloadTestFixture;
			""" );

		try
		{
			StructValueRoots.Dictionary[1] = new KeyValuePair<object, int>( fixture.OldInstance, 1 );

			await fixture.HotloadAsync( configure: x => WatchStatics( x, typeof( StructValueRoots ) ) );

			Assert.AreSame( fixture.Instance, StructValueRoots.Dictionary[1].Key );
		}
		finally
		{
			StructValueRoots.Dictionary.Clear();
		}
	}
}

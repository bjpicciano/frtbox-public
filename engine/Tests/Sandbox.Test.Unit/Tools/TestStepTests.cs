using Facepunch.Frtbox;
using System.Collections.Generic;

namespace ToolsTests;

[TestClass]
public class TestStepTests
{
	[TestMethod]
	public void ListsAreEnforcedBothWays()
	{
		var listed = new Dictionary<string, (string File, string Reason)>
		{
			["A.Listed"] = ("S.core.txt", "X is unimplemented"),
			["A.Flaky"] = ("S.core.txt", "flaky, observed: once"),
			["A.Fixed"] = ("S.core.txt", "X is unimplemented"),
			["A.Gone"] = ("S.core.txt", "X is unimplemented"),
		};
		var results = new Dictionary<string, bool> { ["A.Listed"] = false, ["A.Flaky"] = true, ["A.Fixed"] = true, ["A.New"] = false, ["A.Fine"] = true };

		var verdict = ExpectedFailures.Check( results, listed, filtered: false );
		Assert.IsFalse( verdict.Success );
		CollectionAssert.AreEqual( new[] { "A.New" }, verdict.Unexpected );
		CollectionAssert.AreEqual( new[] { "A.Fixed" }, verdict.NowPassing );
		CollectionAssert.AreEqual( new[] { "A.Gone" }, verdict.Missing );
		Assert.AreEqual( 0, ExpectedFailures.Check( results, listed, filtered: true ).Missing.Count );
	}

	[TestMethod]
	public void RemovingALineKeepsEveryOtherByteOfTheFile()
	{
		const string list = "# c\r\nA.B.Row (1) # r\r\nA.B.Row (2) # r # message: m\r\nA.B.Still # r";
		var removed = new List<string>();

		Assert.AreEqual( "# c\r\nA.B.Row (1) # r\r\n", ExpectedFailures.RemoveLines( list, new HashSet<string> { "A.B.Row (2)", "A.B.Still" }, removed ) );
		CollectionAssert.AreEqual( new[] { "A.B.Row (2)", "A.B.Still" }, removed );
	}
}

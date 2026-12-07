using Frtbox.Backend;
using Frtbox.Backend.Bindings;
using System.Linq;

namespace EngineTests;

[TestClass, DoNotParallelize]
public class BackendRuntimeTests
{
	[TestMethod]
	public void UnimplementedCallsAreCountedAndReported()
	{
		var set = EngineBinding.Set;
		var implemented = Coverage.Implemented( set );
		var binding = set.Bindings.First( b => !implemented[b.Id] && set.UnimplementedCalls( b.Id ) == 0 );

		set.Unimplemented( binding.Id );
		var counted = set.UnimplementedCalls( binding.Id );
		var entries = Reports.Entries( set );
		var tsv = Reports.Tsv( [set] );

		// Keep the process's missing-call report about real calls
		set.Reset( binding.Id );

		Assert.AreEqual( 1, counted );
		Assert.IsTrue( entries.Any( e => e.Member == binding.Name && e.Problem == Reports.Unimplemented ) );
		StringAssert.Contains( tsv, binding.Name );
	}
}

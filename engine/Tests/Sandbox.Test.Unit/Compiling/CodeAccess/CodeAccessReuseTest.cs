using System.Linq;

namespace CompilingTests.CodeAccess;

[TestClass]
[DoNotParallelize]
public class CodeAccessReuseTest
{
	// A fast-hotloadable edit walks only the trees the last successful compile didn't check: the edited tree must still be checked, and one that failed must not be what's kept
	[TestMethod]
	public async Task BodyOnlyEdit_IsCheckedWhenUnchangedTreesAreNot()
	{
		var fileSystem = new MemoryFileSystem();
		fileSystem.WriteAllText( "/Probe.cs", Source( "Probe", "var value = System.Math.Abs( -1 );" ) );
		fileSystem.WriteAllText( "/Other.cs", Source( "Other", "var value = System.Math.Abs( -2 );" ) );

		using var group = new CompileGroup( "CodeAccessReuse" ) { AllowFastHotload = true };
		var compiler = group.GetOrCreateCompiler( "access.reuse" );
		compiler.AddSourceLocation( fileSystem );
		compiler.MarkForRecompile();
		await group.BuildAsync();
		Assert.IsTrue( compiler.Output.Successful, group.BuildResult.BuildDiagnosticsString() );

		fileSystem.WriteAllText( "/Probe.cs", Source( "Probe", "var value = System.IO.File.ReadAllText( \"x\" );" ) );
		compiler.MarkForRecompile();
		await group.BuildAsync();

		Assert.IsFalse( compiler.Output.Successful, "a prohibited API in a body-only edit must fail the build" );
		Assert.IsTrue( compiler.Diagnostics.Any( x => x.Id == "SB500" && x.GetMessage().Contains( "System.IO.File" ) ), group.BuildResult.BuildDiagnosticsString() );

		fileSystem.WriteAllText( "/Other.cs", Source( "Other", "var value = System.Math.Abs( -3 );" ) );
		compiler.MarkForRecompile();
		await group.BuildAsync();

		Assert.IsFalse( compiler.Output.Successful, "the unchanged tree that failed is checked again" );
		Assert.IsTrue( compiler.Diagnostics.Any( x => x.Id == "SB500" && x.GetMessage().Contains( "System.IO.File" ) ), group.BuildResult.BuildDiagnosticsString() );
	}

	static string Source( string type, string statement ) => $$"""
		public static class {{type}}
		{
			public static void Run()
			{
				{{statement}}
			}
		}
		""";
}

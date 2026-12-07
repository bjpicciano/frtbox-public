using System.Linq;

namespace CompilingTests;

[TestClass]
[DoNotParallelize]
public class CompilePrimeTest
{
	// A compiler filled from a cached assembly is primed only from the source that assembly came from, and its next edit to a method body then fast hotloads against it
	[TestMethod]
	public async Task CachedAssembly_PrimesFromItsOwnSource()
	{
		var fileSystem = new MemoryFileSystem();
		fileSystem.WriteAllText( "/Probe.cs", Source( 1 ) );

		// Its own copy of the source: the group drops this compiler undisposed, and its finalizer disposes its source locations
		var firstSource = new MemoryFileSystem();
		firstSource.WriteAllText( "/Probe.cs", Source( 1 ) );

		byte[] dll, cll;
		using ( var first = new CompileGroup( "PrimeSource" ) { AllowFastHotload = true } )
		{
			var compiler = first.GetOrCreateCompiler( "prime.probe" );
			compiler.AddSourceLocation( firstSource );
			compiler.MarkForRecompile();
			await first.BuildAsync();
			Assert.IsTrue( compiler.Output.Successful, first.BuildResult.BuildDiagnosticsString() );
			dll = compiler.Output.AssemblyData;
			cll = compiler.Output.Archive.Serialize();
		}

		using var reader = new System.Reflection.PortableExecutable.PEReader( new System.IO.MemoryStream( dll ) );
		var cachedVersion = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader( reader ).GetAssemblyDefinition().Version;

		using var group = new CompileGroup( "PrimeCached" ) { AllowFastHotload = true };
		var cached = group.GetOrCreateCompiler( "prime.probe" );
		cached.AddSourceLocation( fileSystem );
		cached.UpdateFromCachedAssembly( dll );
		var cachedReference = cached.MetadataReference;

		fileSystem.WriteAllText( "/Probe.cs", Source( 2 ) );
		await group.PrimeAsync( [(cached, cll)] );
		Assert.IsFalse( cached.incrementalState.HasState, "source that isn't what the cached assembly came from primes nothing" );

		fileSystem.WriteAllText( "/Probe.cs", Source( 1 ) );
		await group.PrimeAsync( [(cached, cll)] );
		Assert.IsTrue( cached.incrementalState.HasState );

		fileSystem.WriteAllText( "/Probe.cs", Source( 3 ) );
		cached.MarkForRecompile();
		await group.BuildAsync();
		Assert.IsTrue( cached.Output.Successful, group.BuildResult.BuildDiagnosticsString() );

		var hotload = System.Reflection.Assembly.Load( cached.Output.AssemblyData ).GetCustomAttributes( typeof( SupportsILHotloadAttribute ), false ).Cast<SupportsILHotloadAttribute>().SingleOrDefault();
		Assert.AreEqual( cachedVersion.ToString(), hotload?.PreviousAssemblyVersion );
		Assert.IsTrue( cached.Output.Version > cachedVersion );

		// Once fast hotloaded, what dependents compile against is the cached assembly, which stays loaded
		cached.NotifyFastHotload( cached.Output.Version );
		Assert.AreSame( cachedReference, cached.MetadataReference );
	}

	static string Source( int value ) => $$"""
		public partial class Probe : Sandbox.Component
		{
			public int Read() => {{value}};
		}
		""";
}

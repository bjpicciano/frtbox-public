using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Threading;

namespace Sandbox;

// See CompileGroup.PrimeAsync. The source is read as a build reads it and must serialize to the cached archive byte for byte, so it is what the loaded assembly was built from; it's compiled at that assembly's version, so the next compile's fast hotload names the assembly that's loaded
partial class Compiler
{
	CompilerOutput priming;

	// Later compiles are numbered above the cached assembly, as for one from TryUseCachedAssembly: one that isn't would carry the loaded assembly's version, or an older one
	internal void UpdateFromCachedAssembly( byte[] dll )
	{
		UpdateFromAssembly( dll );
		if ( MetadataReference?.GetMetadata() is not AssemblyMetadata metadata ) return;

		var build = metadata.GetModules()[0].GetMetadataReader().GetAssemblyDefinition().Version.Build;
		int current;
		do current = Volatile.Read( ref compileCounter );
		while ( current < build && Interlocked.CompareExchange( ref compileCounter, build, current ) != current );
	}

	internal async Task PrimeAsync( byte[] cachedArchive )
	{
		if ( cachedArchive is null || incrementalState.HasState || _currentArchive is not null || Output is not { Successful: true } ) return;
		if ( MetadataReference?.GetMetadata() is not AssemblyMetadata metadata ) return;

		var output = new CompilerOutput( this ) { Version = metadata.GetModules()[0].GetMetadataReader().GetAssemblyDefinition().Version };
		var archive = await Task.Run( () =>
		{
			var read = BuildArchive( output );
			return output.Diagnostics.Any( x => x.Severity == DiagnosticSeverity.Error ) || !read.Serialize().AsSpan().SequenceEqual( cachedArchive ) ? null : read;
		} );
		if ( archive is null ) return;

		var refs = await BuildReferencesAsync( archive );
		if ( Group.NeedsBuild ) return;

		var buildResult = BuildResult;
		priming = output;
		try
		{
			await Task.Run( () => BuildInternal( refs, output ) );
		}
		finally
		{
			priming = null;
			BuildResult = buildResult;
		}

		// What it emitted isn't loaded: the cached assembly built from the same source is, and it's what a fast hotload falls back to (NotifyFastHotload), as a first compile's would be
		if ( output.Successful ) _recentMetadataReferences[output.Version] = MetadataReference;

		log.Trace( $"Primed from the cached {output.Version}: {incrementalState.HasState}" );
	}

	// A prime stops once the incremental state and the access check are kept (KeepSucceeded)
	bool Primes( CompilerOutput output ) => output is not null && ReferenceEquals( output, priming );
}

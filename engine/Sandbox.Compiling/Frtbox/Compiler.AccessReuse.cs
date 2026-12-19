using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using System.Collections.Concurrent;
using System.Threading;

namespace Sandbox;

// The access check binds every method body of every tree, as long as emit does. When the generator found only method bodies changed since the last successful compile (it fast hotloads), with the same references and the same compiler-extra source, no tree's declarations changed, so a tree that compile checked binds exactly as it did then: what was found in it stands, and only the trees it didn't check are walked.
partial class Compiler
{
	(WeakReference<CSharpCompilation> Compilation, Dictionary<SyntaxTree, List<Diagnostic>> Trees, HashSet<MetadataReference> References, Microsoft.CodeAnalysis.Text.SourceText Extra) accessChecked, accessWalked;

	bool accessOnlyBodiesChanged;

	// Neither changes the compilation, so emit runs beside the check, and what it made is taken only once the check passes
	EmitBeside emitting;

	// Disposed where the build leaves: one not taken is cancelled and waited for, so what it threw is thrown on the build's thread, as emit's own would be
	sealed class EmitBeside : IDisposable
	{
		readonly CancellationTokenSource cancel = new();
		readonly Task<(EmitResult Result, byte[] Assembly, byte[] Documentation)> task;
		bool taken;

		public EmitOptions Options { get; }

		public EmitBeside( CSharpCompilation compilation, EmitOptions options )
		{
			Options = options;
			var token = cancel.Token;
			task = Task.Run( () =>
			{
				using var xmlStream = new System.IO.MemoryStream();
				using var peStream = new System.IO.MemoryStream();
				var result = compilation.Emit( peStream: peStream, xmlDocumentationStream: xmlStream, options: options, cancellationToken: token );
				return (result, peStream.ToArray(), xmlStream.ToArray());
			}, token );
		}

		public void Cancel() => cancel.Cancel();

		public (EmitResult Result, byte[] Assembly, byte[] Documentation) Take()
		{
			taken = true;
			try { return task.GetAwaiter().GetResult(); }
			finally { cancel.Dispose(); }
		}

		public void Dispose()
		{
			if ( taken ) return;
			taken = true;
			cancel.Cancel();
			try { task.GetAwaiter().GetResult(); }
			catch ( OperationCanceledException ) { }
			finally { cancel.Dispose(); }
		}
	}

	EmitBeside EmitBesideAccessCheck( CSharpCompilation compilation, bool onlyBodiesChanged )
	{
		accessOnlyBodiesChanged = onlyBodiesChanged;
		emitting = null;
		if ( !_config.Whitelist ) return null;

		// As BuildInternal emits: what's emitted with other options is emitted there again (EmittedBesideAccessCheck)
		return emitting = new EmitBeside( compilation, new EmitOptions().WithDebugInformationFormat( DebugInformationFormat.Embedded ) );
	}

	// Null when nothing was emitted beside the check, or with other options than these
	EmitResult EmittedBesideAccessCheck( EmitOptions options, System.IO.Stream peStream, System.IO.Stream xmlStream )
	{
		var beside = emitting;
		emitting = null;
		if ( beside is null ) return null;
		if ( !options.Equals( beside.Options ) )
		{
			beside.Dispose();
			return null;
		}

		var (result, assembly, documentation) = beside.Take();
		peStream.Write( assembly );
		xmlStream?.Write( documentation );
		return result;
	}

	IEnumerable<SyntaxTree> AccessTreesToWalk( CSharpCompilation compilation, CompilerOutput output, ConcurrentBag<Diagnostic> found )
	{
		var extra = CompilerExtraText( output );
		var checkedBefore = accessChecked;
		if ( !accessOnlyBodiesChanged || checkedBefore.Trees is null || extra is null || checkedBefore.Extra is null || !extra.ContentEquals( checkedBefore.Extra ) || !checkedBefore.References.SetEquals( compilation.References ) )
		{
			return compilation.SyntaxTrees;
		}

		var walk = new List<SyntaxTree>();
		foreach ( var tree in compilation.SyntaxTrees )
		{
			if ( !checkedBefore.Trees.TryGetValue( tree, out var diagnostics ) )
			{
				walk.Add( tree );
				continue;
			}

			foreach ( var diagnostic in diagnostics ) found.Add( diagnostic );
		}

		return walk;
	}

	void AccessCheckDone( CSharpCompilation compilation, CompilerOutput output, IEnumerable<Diagnostic> found )
	{
		// The build fails on these, so it won't take what's emitted
		if ( found.Any( x => x.Severity == DiagnosticSeverity.Error ) || output.Diagnostics.Any( x => x.Severity == DiagnosticSeverity.Error ) ) emitting?.Cancel();

		var trees = compilation.SyntaxTrees.ToDictionary( x => x, _ => new List<Diagnostic>() );
		foreach ( var diagnostic in found )
		{
			// One not in a tree can't be kept with it, so nothing of this check is kept
			if ( diagnostic.Location.SourceTree is not { } tree || !trees.TryGetValue( tree, out var list ) )
			{
				accessWalked = default;
				return;
			}

			list.Add( diagnostic );
		}

		accessWalked = (new WeakReference<CSharpCompilation>( compilation ), trees, compilation.References.ToHashSet(), CompilerExtraText( output ));
	}

	// From the archive's sources: asking it for its syntax trees parses and keeps them all, which a runtime build doesn't
	static Microsoft.CodeAnalysis.Text.SourceText CompilerExtraText( CompilerOutput output ) =>
		output.Archive.Sources.FirstOrDefault( x => x.FilePath == CompilerExtraPath ).Text is { } text ? Microsoft.CodeAnalysis.Text.SourceText.From( text ) : null;

	// After a compile succeeded. Its check is kept, as the generator compares the next compile with this one
	void KeepSucceeded( CSharpCompilation succeeded )
	{
		accessChecked = accessWalked.Compilation is { } walked && walked.TryGetTarget( out var compilation ) && ReferenceEquals( compilation, succeeded ) ? accessWalked : default;
		accessWalked = default;
	}
}

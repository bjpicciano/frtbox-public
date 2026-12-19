using System.Threading;

namespace Borealis.Slang;

public static partial class SurfaceDeclarations
{
	// Waiting on the main thread, its synchronization context runs queued work, which can ask for the block being generated (a preview captured while a frame records) and be refused by its Lazy. The reflection needs nothing of the main thread.
	static MaterialLayout ReflectLayoutAlone( SlangCompiler compiler, string path, ShaderDeclaration declaration )
	{
		var context = SynchronizationContext.Current;
		SynchronizationContext.SetSynchronizationContext( null );
		try
		{
			return compiler.ReflectLayout( path, declaration );
		}
		finally
		{
			SynchronizationContext.SetSynchronizationContext( context );
		}
	}
}

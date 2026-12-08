using System.Reflection;

namespace Sandbox;

internal static partial class ReflectionUtility
{
	static volatile bool preJitStopped;

	/// <summary>Stop every <see cref="PreJITAsync"/> started so far, and any started later, at its next type, so none competes with shutting down.</summary>
	internal static void StopPreJIT() => preJitStopped = true;

	// An assembly compiled ahead of time has its code already: preparing it again only loads every type it names. None starts once shutting down has stopped them
	static bool PreJitSkipped( Assembly asm ) => preJitStopped || IsReadyToRun( asm );

	static bool IsReadyToRun( Assembly asm )
	{
		if ( asm.IsDynamic || string.IsNullOrEmpty( asm.Location ) ) return false;

		try
		{
			using var stream = System.IO.File.OpenRead( asm.Location );
			using var pe = new System.Reflection.PortableExecutable.PEReader( stream );
			return pe.PEHeaders.CorHeader?.ManagedNativeHeaderDirectory.Size > 0;
		}
		catch ( Exception e ) when ( e is System.IO.IOException or UnauthorizedAccessException or BadImageFormatException )
		{
			return false;
		}
	}
}

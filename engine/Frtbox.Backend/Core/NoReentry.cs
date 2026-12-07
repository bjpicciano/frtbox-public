using System;
using System.Threading;

namespace Frtbox.Backend.Core;

// The engine's ExpirableSynchronizationContext.Wait runs queued continuations (game code) while the main thread blocks;
// without a context a native call's wait only waits. What is waited for must not need the main thread.
internal readonly struct NoReentry : IDisposable
{
	readonly SynchronizationContext context;

	NoReentry( SynchronizationContext context )
	{
		this.context = context;
		SynchronizationContext.SetSynchronizationContext( null );
	}

	public static NoReentry Enter() => SynchronizationContext.Current is { } current ? new NoReentry( current ) : default;

	public void Dispose()
	{
		if ( context is not null ) SynchronizationContext.SetSynchronizationContext( context );
	}
}

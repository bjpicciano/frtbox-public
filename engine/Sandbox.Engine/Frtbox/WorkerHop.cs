using System.Runtime.CompilerServices;
using System.Threading;

namespace Sandbox;

// Awaited, it continues the method on a pool thread: what an upstream method does on disk after it is made there rather than on the caller's thread
internal readonly struct WorkerHop( CancellationToken ct ) : INotifyCompletion
{
	public static WorkerHop Switch( CancellationToken ct ) => new( ct );

	public WorkerHop GetAwaiter() => this;

	public bool IsCompleted => false;

	public void OnCompleted( Action continuation ) => ThreadPool.QueueUserWorkItem( static c => c(), continuation, preferLocal: false );

	// As Task.Run( work, ct ) does: cancelled before it runs on the worker, it throws there and doesn't run
	public void GetResult()
	{
		if ( ct.IsCancellationRequested ) throw new TaskCanceledException( null, null, ct );
	}
}

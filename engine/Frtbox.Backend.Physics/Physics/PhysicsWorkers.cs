using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Physics;

// One pool for every world: Box3D's own scheduler would start threads per world. An item goes back to the spares only when its queue entry and its waiter have both let it go
internal static unsafe class PhysicsWorkers
{
	// At most four keeps a busy machine from being saturated by physics; Box3D's results do not depend on the count
	public static readonly int Count = int.TryParse( Environment.GetEnvironmentVariable( "FRTBOX_PHYSICS_WORKERS" ), out var asked ) && asked > 0
		? Math.Min( asked, 32 )
		: Math.Clamp( Environment.ProcessorCount / 4, 1, 4 );

	sealed class WorkItem
	{
		public delegate* unmanaged[Cdecl]< void*, void > Task;
		public void* Context;
		public int State; // 0 queued, 1 running, 2 done
		public int Holders; // the queue entry and the waiter
		public readonly ManualResetEventSlim Done = new( false, 100 );
		public GCHandle Handle;
	}

	static readonly ConcurrentQueue<WorkItem> queue = new();
	static readonly ConcurrentBag<WorkItem> spare = [];
	static readonly SemaphoreSlim available = new( 0 );
	static int started;

	public static void Start()
	{
		if ( Interlocked.Exchange( ref started, 1 ) != 0 ) return;
		for ( int i = 0; i < Count - 1; i++ )
			new Thread( Work ) { IsBackground = true, Name = $"Physics worker {i + 1}" }.Start();
	}

	public static void* Enqueue( delegate* unmanaged[Cdecl]< void*, void > task, void* taskContext )
	{
		if ( !spare.TryTake( out var item ) )
		{
			item = new WorkItem();
			item.Handle = GCHandle.Alloc( item );
		}

		// Nothing else references a spare item: set it up completely, then publish it (the queue's enqueue is a fence)
		item.Task = task;
		item.Context = taskContext;
		item.Done.Reset();
		item.State = 0;
		item.Holders = 2;
		queue.Enqueue( item );
		available.Release();
		return (void*)GCHandle.ToIntPtr( item.Handle );
	}

	public static void Finish( void* userTask )
	{
		var item = (WorkItem)GCHandle.FromIntPtr( (nint)userTask ).Target!;
		if ( !Run( item ) ) item.Done.Wait();
		Release( item );
	}

	static void Release( WorkItem item )
	{
		if ( Interlocked.Decrement( ref item.Holders ) == 0 ) spare.Add( item );
	}

	static bool Run( WorkItem item )
	{
		if ( Interlocked.CompareExchange( ref item.State, 1, 0 ) != 0 ) return false;
		item.Task( item.Context );
		Volatile.Write( ref item.State, 2 );
		item.Done.Set();
		return true;
	}

	static void Work()
	{
		while ( true )
		{
			available.Wait();
			if ( !queue.TryDequeue( out var item ) ) continue;
			Run( item );
			Release( item );
		}
	}
}

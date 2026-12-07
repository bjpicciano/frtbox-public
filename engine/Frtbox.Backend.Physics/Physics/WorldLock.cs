using System.Runtime.InteropServices;

namespace Frtbox.Backend.Physics;

// ReaderWriterLockSlim's recursion rules, without its one internal spin lock that queued traces from many threads: readers count in per-thread slots on their own cache lines
internal sealed class WorldLock
{
	const int Slots = 32;

	[StructLayout( LayoutKind.Explicit, Size = 64 )]
	struct Slot
	{
		[FieldOffset( 0 )] public int Readers;
	}

	readonly Slot[] slots = new Slot[Slots];
	readonly object gate = new();
	readonly ManualResetEventSlim drained = new( false, 0 );
	int writing;
	int writeDepth;
	volatile int owner;

	[ThreadStatic] static Held[] held;
	[ThreadStatic] static int heldCount;
	[ThreadStatic] static int threadNumber;
	static int threads;

	struct Held
	{
		public WorldLock Lock;
		public int Depth;
	}

	static int ThreadSlot
	{
		get
		{
			if ( threadNumber == 0 ) threadNumber = Interlocked.Increment( ref threads );
			return threadNumber & (Slots - 1);
		}
	}

	static int CurrentThread => Environment.CurrentManagedThreadId;

	public bool IsReadLockHeld => Find() >= 0;

	public bool IsWriteLockHeld => owner == CurrentThread;

	public void EnterReadLock()
	{
		var i = Find();
		if ( i >= 0 )
		{
			held[i].Depth++;
			return;
		}

		ref var readers = ref slots[ThreadSlot].Readers;
		if ( owner != CurrentThread )
		{
			while ( true )
			{
				Interlocked.Increment( ref readers );
				if ( Volatile.Read( ref writing ) == 0 ) break;

				Interlocked.Decrement( ref readers );
				Left();
				lock ( gate ) { }
			}
		}
		else
		{
			// Reading under this thread's own write lock; counted, so the read outlasts the write as it may
			Interlocked.Increment( ref readers );
		}

		Add();
	}

	public void ExitReadLock()
	{
		var i = Find();
		if ( i < 0 ) throw new SynchronizationLockException( "The read lock is being released without being held." );
		if ( --held[i].Depth > 0 ) return;

		held[i] = held[--heldCount];
		held[heldCount] = default;
		Interlocked.Decrement( ref slots[ThreadSlot].Readers );
		Left();
	}

	public void EnterWriteLock()
	{
		var me = CurrentThread;
		if ( owner == me )
		{
			writeDepth++;
			return;
		}

		if ( Find() >= 0 ) throw new LockRecursionException( "Write lock may not be acquired with read lock held." );

		Monitor.Enter( gate );
		owner = me;
		writeDepth = 1;
		Interlocked.Exchange( ref writing, 1 );

		// Never SpinWait's Sleep(1): a whole timer tick (15.6 ms on Windows) for a flush on a job thread
		var spin = new SpinWait();
		while ( !Drained() )
		{
			if ( spin.Count < 30 )
			{
				spin.SpinOnce( -1 );
				continue;
			}

			drained.Reset();
			if ( Drained() ) break;
			drained.Wait( 50 );
		}
	}

	// Never waits, for a thread that holds another world's lock: two worlds taking each other's would wait forever
	public bool TryEnterWriteLock()
	{
		if ( owner == CurrentThread || Find() >= 0 ) return false;
		if ( !Monitor.TryEnter( gate ) ) return false;

		Interlocked.Exchange( ref writing, 1 );
		if ( !Drained() )
		{
			Volatile.Write( ref writing, 0 );
			Monitor.Exit( gate );
			return false;
		}

		owner = CurrentThread;
		writeDepth = 1;
		return true;
	}

	bool Drained()
	{
		for ( int i = 0; i < Slots; i++ )
		{
			if ( Volatile.Read( ref slots[i].Readers ) != 0 ) return false;
		}

		return true;
	}

	void Left()
	{
		if ( Volatile.Read( ref writing ) != 0 ) drained.Set();
	}

	public void ExitWriteLock()
	{
		if ( owner != CurrentThread ) throw new SynchronizationLockException( "The write lock is being released without being held." );
		if ( --writeDepth > 0 ) return;

		owner = 0;
		Volatile.Write( ref writing, 0 );
		Monitor.Exit( gate );
	}

	int Find()
	{
		var list = held;
		for ( int i = 0; i < heldCount; i++ )
		{
			if ( list[i].Lock == this ) return i;
		}

		return -1;
	}

	void Add()
	{
		held ??= new Held[4];
		if ( heldCount == held.Length ) Array.Resize( ref held, held.Length * 2 );
		held[heldCount++] = new Held { Lock = this, Depth = 1 };
	}
}

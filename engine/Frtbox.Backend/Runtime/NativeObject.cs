using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace Frtbox.Backend;

internal abstract class NativeObject : INativeObject
{
	internal IntPtr handle;
	private int managedHandle;
	private int freed;

	public IntPtr Handle => handle != IntPtr.Zero || IsFreed ? handle : Handles.Allocate( this );

	public bool HasHandle => handle != IntPtr.Zero;

	public bool IsFreed => Volatile.Read( ref freed ) != 0;

	protected virtual string ManagedHandleType => null;

	public int ManagedHandle
	{
		get
		{
			var id = Volatile.Read( ref managedHandle );
			if ( id == 0 && ManagedHandleType != null && !IsFreed )
			{
				RegisterManagedHandle();
				id = Volatile.Read( ref managedHandle );
			}

			return id;
		}
	}

	// Must run within the managed caller's creation call before anything else crosses to managed: managed passes the object to adopt through HandleIndex.nextObject, which the next registration on the thread takes
	protected void RegisterManagedHandle()
	{
		lock ( this )
		{
			if ( managedHandle != 0 || IsFreed ) return;

			var type = ManagedHandleType ?? throw new InvalidOperationException( $"{GetType().Name} has no ManagedHandleType" );
			var id = Bindings.ManagedCall.HandleIndex.RegisterHandle( Handle, Sandbox.StringToken.FindOrCreate( type ) );
			if ( id > 0 ) Volatile.Write( ref managedHandle, id );
		}
	}

	public void Free()
	{
		if ( Interlocked.Exchange( ref freed, 1 ) != 0 ) return;

		Handles.Release( this );

		var managed = Interlocked.Exchange( ref managedHandle, 0 );
		if ( managed > 0 )
		{
			Bindings.ManagedCall.HandleIndex.FreeHandle( managed );
		}

		if ( DeferOnFree ) DeferredFree.Enqueue( this );
		else OnFree();
	}

	protected virtual void OnFree()
	{
	}

	protected virtual bool DeferOnFree => false;

	internal void RunOnFree() => OnFree();

	public override string ToString() => $"{GetType().Name} {handle:x}";
}

internal static class DeferredFree
{
	public static readonly TimeSpan GracePeriod = TimeSpan.FromMilliseconds( 250 );

	private static readonly Queue<(long Due, NativeObject Object)> queue = new();
	private static Timer timer;

	public static void Enqueue( NativeObject o )
	{
		lock ( queue )
		{
			queue.Enqueue( (Stopwatch.GetTimestamp() + (long)(GracePeriod.TotalSeconds * Stopwatch.Frequency), o) );
			timer ??= new Timer( _ => Drain( false ), null, 100, 100 );
		}
	}

	public static void Drain( bool all )
	{
		while ( true )
		{
			NativeObject next;
			lock ( queue )
			{
				if ( queue.Count == 0 || (!all && queue.Peek().Due > Stopwatch.GetTimestamp()) ) return;
				next = queue.Dequeue().Object;
			}

			try
			{
				next.RunOnFree();
			}
			catch ( Exception e )
			{
				Runtime.Log( $"{next.GetType().FullName}.OnFree threw {e}" );
			}
		}
	}
}

internal abstract class NativeResource : NativeObject, INativeResource
{
	private int strongHandles;

	public int StrongHandles => strongHandles;

	internal void AddStrongHandle() => Interlocked.Increment( ref strongHandles );

	internal void RemoveStrongHandle()
	{
		if ( Interlocked.Decrement( ref strongHandles ) == 0 )
		{
			OnUnreferenced();
		}
	}

	// Can run on the finalizer thread: managed code destroys strong handles from finalizers
	protected virtual void OnUnreferenced()
	{
	}
}

internal sealed class StrongHandle : NativeObject
{
	public INativeResource Target { get; }

	public StrongHandle( INativeResource target )
	{
		Target = target;
		(target as NativeResource)?.AddStrongHandle();
	}

	protected override void OnFree()
	{
		(Target as NativeResource)?.RemoveStrongHandle();
	}
}

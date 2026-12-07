using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Frtbox.Backend;

// Freeing a slot bumps its generation, so a stale handle resolves to null; slots are reused only once MinFreeSlots are free so a generation takes billions of frees to wrap
internal static class Handles
{
	private static readonly object Sync = new();
	private static NativeObject[] objects = new NativeObject[4096];
	private static uint[] generations = new uint[4096];
	private static readonly Queue<int> freeSlots = new();
	private const int MinFreeSlots = 4096;
	private static int nextSlot = 1;
	private static int live;

	public static int Count => live;

	internal static IntPtr Allocate( NativeObject o )
	{
		lock ( Sync )
		{
			if ( o.handle != IntPtr.Zero || o.IsFreed ) return o.handle;

			int slot;
			if ( freeSlots.Count >= MinFreeSlots )
			{
				slot = freeSlots.Dequeue();
			}
			else
			{
				slot = nextSlot++;
				if ( slot >= objects.Length )
				{
					Array.Resize( ref generations, objects.Length * 2 );
					var grown = new NativeObject[objects.Length * 2];
					Array.Copy( objects, grown, objects.Length );
					objects = grown;
				}
			}

			uint generation = ++generations[slot];
			if ( generation == 0 ) generation = generations[slot] = 1;

			var h = (IntPtr)(long)(((ulong)generation << 32) | (uint)slot);
			o.handle = h;
			objects[slot] = o;
			live++;
			return h;
		}
	}

	internal static void Release( NativeObject o )
	{
		lock ( Sync )
		{
			var h = o.handle;
			if ( h == IntPtr.Zero ) return;

			int slot = (int)(uint)(ulong)(long)h;
			if ( objects[slot] == o )
			{
				objects[slot] = null;
				freeSlots.Enqueue( slot );
				live--;
			}

			o.handle = IntPtr.Zero;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static object Get( IntPtr h )
	{
		uint slot = (uint)(ulong)(long)h;
		var table = objects;
		if ( slot >= (uint)table.Length ) return null;

		var o = table[slot];
		return o is not null && o.handle == h ? o : null;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static T Get<T>( IntPtr h ) where T : class => Get( h ) as T;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static T Arg<T>( IntPtr h, BindingSet set, int id ) where T : class
	{
		if ( h == IntPtr.Zero ) return null;

		var o = Get( h ) as T;
		if ( o is null ) set.DeadObject( id );
		return o;
	}

	public static T ResourceArg<T>( IntPtr h, BindingSet set, int id ) where T : class
	{
		if ( h == IntPtr.Zero ) return null;
		if ( Get( h ) is not StrongHandle s ) { set.DeadObject( id ); return null; }
		return s.Target as T;
	}

	public static bool IsStrongHandle( IntPtr h ) => Get( h ) is StrongHandle;

	public static void Free( IntPtr h )
	{
		(Get( h ) as NativeObject)?.Free();
	}

	public static IntPtr ToHandle( object o )
	{
		if ( o is null ) return IntPtr.Zero;
		if ( o is NativeObject n ) return n.Handle;

		throw new InvalidOperationException( $"{o.GetType().FullName} crosses to managed code but doesn't derive from {nameof( NativeObject )}" );
	}

	public static int ToManagedHandle( object o )
	{
		if ( o is null ) return 0;
		if ( o is NativeObject n ) return n.ManagedHandle;

		throw new InvalidOperationException( $"{o.GetType().FullName} crosses to managed code but doesn't derive from {nameof( NativeObject )}" );
	}

	// Like native, a null resource still gets a handle: an invalid one
	public static IntPtr NewStrongHandle( INativeResource resource ) => new StrongHandle( resource ).Handle;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static T GetResource<T>( IntPtr strongHandle ) where T : class => (Get( strongHandle ) as StrongHandle)?.Target as T;

	public static IntPtr CopyStrongHandle( IntPtr strongHandle ) => Get( strongHandle ) is StrongHandle s ? NewStrongHandle( s.Target ) : IntPtr.Zero;

	public static void DestroyStrongHandle( IntPtr strongHandle ) => (Get( strongHandle ) as StrongHandle)?.Free();

	public static IntPtr ResourceBinding( IntPtr strongHandle ) => GetResource<object>( strongHandle ) is { } r ? ToHandle( r ) : IntPtr.Zero;
}

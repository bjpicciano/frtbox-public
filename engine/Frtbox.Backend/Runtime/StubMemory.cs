using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Frtbox.Backend;

// Zeroed again on every return: the wrapper reads asref results in place, and an earlier caller may have written through the block
internal static unsafe class StubMemory
{
	private static readonly ConcurrentDictionary<(int, int), IntPtr> blocks = new();

	public static IntPtr Zeroed( int bindingId, int size )
	{
		size = Math.Max( size, 1 );
		var block = blocks.GetOrAdd( (bindingId, size), _ => (IntPtr)NativeMemory.AllocZeroed( (nuint)size ) );
		NativeMemory.Clear( (void*)block, (nuint)size );
		return block;
	}
}

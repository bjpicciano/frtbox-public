using System;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

// The C runtime's malloc and free, which the Qt glue uses too, so either side may release what the other allocated.
internal sealed class InteropMemory : IInteropMemoryStatic
{
	unsafe void IInteropMemoryStatic.Free( IntPtr data ) => NativeMemory.Free( (void*)data );

	unsafe IntPtr IInteropMemoryStatic.Alloc( ulong size ) => (IntPtr)NativeMemory.Alloc( (nuint)Math.Max( size, 1UL ) );
}

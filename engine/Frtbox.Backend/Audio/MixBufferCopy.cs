using System;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed unsafe class MixBufferCopy : INativeLowLevelStatic
{
	void INativeLowLevelStatic.Copy( IntPtr dest, IntPtr src, long count )
	{
		if ( count <= 0 || dest == IntPtr.Zero || src == IntPtr.Zero || dest == src ) return;
		Buffer.MemoryCopy( (void*)src, (void*)dest, count, count );
	}
}

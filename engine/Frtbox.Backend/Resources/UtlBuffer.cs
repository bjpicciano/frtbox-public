using System;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Resources;

// Pinned, so the address stays put while managed code copies from it
internal sealed class ManagedBuffer : NativeObject, ICUtlBuffer
{
	byte[] bytes;

	public ManagedBuffer( ReadOnlySpan<byte> data )
	{
		bytes = GC.AllocateUninitializedArray<byte>( data.Length, pinned: true );
		data.CopyTo( bytes );
	}

	void ICUtlBuffer.Dispose() => bytes = null;

	IntPtr ICUtlBuffer.Base() => bytes is { Length: > 0 } b ? Marshal.UnsafeAddrOfPinnedArrayElement( b, 0 ) : IntPtr.Zero;

	int ICUtlBuffer.TellMaxPut() => bytes?.Length ?? 0;
}

internal sealed class ManagedBufferFactory : ICUtlBufferStatic
{
	ICUtlBuffer ICUtlBufferStatic.Create() => new ManagedBuffer( [] );
}

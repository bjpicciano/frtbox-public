using System;
using System.Collections.Generic;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

internal abstract class UtlVector<T> : NativeObject
{
	internal readonly List<T> Items;

	protected UtlVector( int capacity ) => Items = new List<T>( Math.Max( 0, capacity ) );

	protected int Count() => Items.Count;

	protected void SetCount( int count )
	{
		if ( count < 0 ) count = 0;
		if ( count < Items.Count ) Items.RemoveRange( count, Items.Count - count );
		while ( Items.Count < count ) Items.Add( default );
	}

	protected T Element( int i ) => (uint)i < (uint)Items.Count ? Items[i] : default;

	T[] based;

	// Native hands out its own storage. Ours is a list the collector may move, so the caller reads a pinned copy: good until the next call, and a write through it doesn't reach the vector.
	protected IntPtr Base()
	{
		var items = System.Runtime.InteropServices.CollectionsMarshal.AsSpan( Items );
		if ( items.IsEmpty ) return IntPtr.Zero;
		if ( based is null || based.Length < items.Length ) based = GC.AllocateUninitializedArray<T>( Math.Max( items.Length, 2 * (based?.Length ?? 0) ), pinned: true );
		items.CopyTo( based );
		return System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement( based, 0 );
	}
}

internal sealed class UtlVectorVector( int capacity ) : UtlVector<Vector3>( capacity ), ICUtlVectorVector
{
	void ICUtlVectorVector.DeleteThis() { }
	int ICUtlVectorVector.Count() => Count();
	void ICUtlVectorVector.SetCount( int count ) => SetCount( count );
	Vector3 ICUtlVectorVector.Element( int i ) => Element( i );
	IntPtr ICUtlVectorVector.Base() => Base();

	sealed class Factory : ICUtlVectorVectorStatic
	{
		ICUtlVectorVector ICUtlVectorVectorStatic.Create( int growsize, int initialcapacity ) => new UtlVectorVector( initialcapacity );
	}
}

internal sealed class UtlVectorUInt32( int capacity ) : UtlVector<uint>( capacity ), ICUtlVectorUInt32
{
	void ICUtlVectorUInt32.DeleteThis() { }
	int ICUtlVectorUInt32.Count() => Count();
	void ICUtlVectorUInt32.SetCount( int count ) => SetCount( count );
	uint ICUtlVectorUInt32.Element( int i ) => Element( i );
	IntPtr ICUtlVectorUInt32.Base() => Base();

	sealed class Factory : ICUtlVectorUInt32Static
	{
		ICUtlVectorUInt32 ICUtlVectorUInt32Static.Create( int growsize, int initialcapacity ) => new UtlVectorUInt32( initialcapacity );
	}
}

internal sealed class UtlVectorFloat( int capacity ) : UtlVector<float>( capacity ), ICUtlVectorFloat
{
	void ICUtlVectorFloat.DeleteThis() { }
	int ICUtlVectorFloat.Count() => Count();
	void ICUtlVectorFloat.SetCount( int count ) => SetCount( count );
	float ICUtlVectorFloat.Element( int i ) => Element( i );
	void ICUtlVectorFloat.Add( float value ) => Items.Add( value );

	sealed class Factory : ICUtlVectorFloatStatic
	{
		ICUtlVectorFloat ICUtlVectorFloatStatic.Create( int growsize, int initialcapacity ) => new UtlVectorFloat( initialcapacity );
	}
}

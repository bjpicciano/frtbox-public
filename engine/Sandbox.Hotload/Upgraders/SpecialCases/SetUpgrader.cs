using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Sandbox.Upgraders.SpecialCases;

[UpgraderGroup( typeof( CollectionsUpgraderGroup ) )]
internal abstract partial class BaseSetUpgrader( Type genericTypeDefinition ) // f&rtbox: partial, for Frtbox/CollectionWrappers.cs
	: KeyedCollectionUpgrader<object>( genericTypeDefinition )
{
	private sealed partial class Wrapper<T>( ISet<T> set ) : ICollectionWrapper // f&rtbox: partial, for Frtbox/CollectionWrappers.cs
	{
		public IEnumerator<object> GetEnumerator() => set.Cast<object>().GetEnumerator();

		IEnumerator IEnumerable.GetEnumerator() => set.GetEnumerator();

		public int? Count => set.Count;

		public void Clear() => set.Clear();

		public bool Add( object item ) => set.Add( (T)item );
	}

	protected override object GetKey( object item ) => item;
	protected override ICollectionWrapper Wrap( object collection )
	{
		if ( WrapCached( collection ) is { } wrapped ) return wrapped; // f&rtbox: one constructor per collection type, not a generic instantiation per call; a swap wraps every set three times
		var elemType = collection.GetType().GetGenericArguments()[0];
		var wrapperType = typeof( Wrapper<> ).MakeGenericType( elemType );

		return (ICollectionWrapper)Activator.CreateInstance( wrapperType, collection )!;
	}
}

[UpgraderGroup( typeof( CollectionsUpgraderGroup ) )]
internal class HashSetUpgrader() : BaseSetUpgrader( typeof( HashSet<> ) );

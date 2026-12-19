using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Sandbox.Upgraders.SpecialCases;

#nullable enable

/// <summary>
/// Base upgrader for <see cref="IDictionary"/> implementations.
/// </summary>
internal abstract partial class BaseDictionaryUpgrader( Type genericTypeDefinition ) // f&rtbox: partial, for Frtbox/CollectionWrappers.cs
	: KeyedCollectionUpgrader<DictionaryEntry>( genericTypeDefinition )
{
	private sealed partial class Wrapper<TKey, TValue>( IDictionary<TKey, TValue> dict ) : ICollectionWrapper // f&rtbox: partial, for Frtbox/CollectionWrappers.cs
	{
		public IEnumerator<DictionaryEntry> GetEnumerator() => dict
			.Select( x => new DictionaryEntry( x.Key!, x.Value ) )
			.GetEnumerator();

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		public int? Count => dict.Count;
		public void Clear() => dict.Clear();

		public bool Add( DictionaryEntry item )
		{
			dict.Add( (TKey)item.Key, (TValue)item.Value! );
			return true;
		}
	}

	protected override object GetKey( DictionaryEntry item ) => item.Key;
	protected override DictionaryEntry UpgradeItem( DictionaryEntry item ) =>
		new( GetNewInstance( item.Key )!, GetNewInstance( item.Value ) );

	protected override ICollectionWrapper Wrap( object collection )
	{
		if ( WrapCached( collection ) is { } wrapped ) return wrapped; // f&rtbox: as BaseSetUpgrader.Wrap
		var typeArgs = collection.GetType().GetGenericArguments();
		var wrapperType = typeof( Wrapper<,> ).MakeGenericType( typeArgs );

		return (ICollectionWrapper)Activator.CreateInstance( wrapperType, collection )!;
	}
}

[UpgraderGroup( typeof( CollectionsUpgraderGroup ) )]
internal class DictionaryUpgrader() : BaseDictionaryUpgrader( typeof( Dictionary<,> ) );

[UpgraderGroup( typeof( CollectionsUpgraderGroup ) )]
internal class SortedDictionaryUpgrader() : BaseDictionaryUpgrader( typeof( SortedDictionary<,> ) );

[UpgraderGroup( typeof( CollectionsUpgraderGroup ) )]
internal class ConcurrentDictionaryUpgrader() : BaseDictionaryUpgrader( typeof( ConcurrentDictionary<,> ) );

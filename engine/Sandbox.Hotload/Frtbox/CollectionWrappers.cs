using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace Sandbox.Upgraders.SpecialCases;

#nullable enable

static class CollectionWrappers
{
	// A wrapper's one constructor takes the collection it wraps
	public static Func<object, T> Constructor<T>( Type wrapperType )
	{
		var collection = Expression.Parameter( typeof( object ) );
		var ctor = wrapperType.GetConstructors()[0];
		var wrapped = Expression.Convert( collection, ctor.GetParameters()[0].ParameterType );
		return Expression.Lambda<Func<object, T>>( Expression.Convert( Expression.New( ctor, wrapped ), typeof( T ) ), collection ).Compile();
	}
}

internal abstract partial class KeyedCollectionUpgrader<TItem>
{
	// A collection upgraded in place whose items all came back as themselves, each still found where it's stored, already holds what refilling it would.
	// It isn't emptied yet, so it still lists its old items in the order they were snapshotted in.
	// A struct comes back in the same box with its fields upgraded, which the collection's own copy doesn't see, so only values that can't hold a reference count as unchanged; a null is refilled, which warns of it
	private static bool Unchanged( TItem[] upgraded, ICollectionWrapper collection )
	{
		var index = 0;
		foreach ( var oldItem in collection )
		{
			if ( index == upgraded.Length ) return false;
			var newItem = upgraded[index++];
			var same = oldItem is DictionaryEntry oldEntry && newItem is DictionaryEntry newEntry
				? Same( oldEntry.Key, newEntry.Key, allowNull: false ) && Same( oldEntry.Value, newEntry.Value, allowNull: true )
				: Same( oldItem, newItem, allowNull: false );
			if ( !same || !collection.Contains( newItem ) ) return false;
		}

		return index == upgraded.Length;
	}

	private static bool Same( object? oldValue, object? newValue, bool allowNull ) => ReferenceEquals( oldValue, newValue ) && (oldValue is null
		? allowNull
		: oldValue.GetType() is not { IsValueType: true } type || type.IsPrimitive || type.IsEnum || type == typeof( Guid ) || type == typeof( decimal ));
}

internal abstract partial class BaseSetUpgrader
{
	private static readonly ConditionalWeakTable<Type, Func<object, ICollectionWrapper>> Wrappers = new();

	private static ICollectionWrapper WrapCached( object collection ) => Wrappers.GetValue( collection.GetType(), type => CollectionWrappers.Constructor<ICollectionWrapper>( typeof( Wrapper<> ).MakeGenericType( type.GetGenericArguments()[0] ) ) )( collection );

	private sealed partial class Wrapper<T>
	{
		// The item's own entry, not another that now equals it
		public bool Contains( object item ) => typeof( T ).IsValueType || set is not HashSet<T> hashSet
			? set.Contains( (T)item )
			: hashSet.TryGetValue( (T)item, out var found ) && ReferenceEquals( found, item );
	}
}

internal abstract partial class BaseDictionaryUpgrader
{
	private static readonly ConditionalWeakTable<Type, Func<object, ICollectionWrapper>> Wrappers = new();

	private static ICollectionWrapper WrapCached( object collection ) => Wrappers.GetValue( collection.GetType(), type => CollectionWrappers.Constructor<ICollectionWrapper>( typeof( Wrapper<,> ).MakeGenericType( type.GetGenericArguments() ) ) )( collection );

	private sealed partial class Wrapper<TKey, TValue>
	{
		// The entry's own value, so a key that now equals another's is caught where their values differ
		public bool Contains( DictionaryEntry item ) => dict.TryGetValue( (TKey)item.Key, out var value ) && (typeof( TValue ).IsValueType
			? EqualityComparer<TValue>.Default.Equals( value, (TValue)item.Value! )
			: ReferenceEquals( value, item.Value ));
	}
}

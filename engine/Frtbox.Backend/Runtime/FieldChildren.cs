using System;
using System.Threading;

namespace Frtbox.Backend;

internal static class FieldChildren
{
	public static T Get<T>( ref T field, Func<T> create ) where T : class
	{
		var existing = Volatile.Read( ref field );
		if ( existing is not null ) return existing;

		var created = create();
		var winner = Interlocked.CompareExchange( ref field, created, null );
		if ( winner is null ) return created;

		(created as NativeObject)?.Free();
		return winner;
	}

	public static void Free<T>( ref T field ) where T : class
	{
		(Interlocked.Exchange( ref field, null ) as NativeObject)?.Free();
	}
}

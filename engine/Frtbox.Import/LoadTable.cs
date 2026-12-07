using System.Collections.Concurrent;

namespace Frtbox.Import;

// Weak references, so intermediates such as a parsed mesh file are collected once the models built from them are done. A failed load stays failed until Clear.
internal sealed class LoadTable<TKey, T> where TKey : notnull where T : class
{
	sealed class Slot
	{
		public Task<T?>? Running;
		public WeakReference<T>? Done;
		public bool DoneNull;
		public Task<T?>? Failed;
	}

	readonly ConcurrentDictionary<TKey, Slot> map;

	public LoadTable( IEqualityComparer<TKey>? comparer = null ) => map = new ConcurrentDictionary<TKey, Slot>( comparer );

	public Task<T?> Get( TKey key, Func<Task<T?>> start )
	{
		var slot = map.GetOrAdd( key, _ => new Slot() );
		lock ( slot )
		{
			if ( slot.DoneNull ) return Task.FromResult<T?>( null );
			if ( slot.Done is { } weak && weak.TryGetTarget( out var value ) ) return Task.FromResult<T?>( value );
			if ( slot.Running is { } running ) return running;
			if ( slot.Failed is { } failed ) return failed;
			var task = Task.Run( start );
			slot.Running = task;
			task.ContinueWith( t =>
			{
				lock ( slot )
				{
					slot.Running = null;
					if ( !t.IsCompletedSuccessfully ) slot.Failed = t;
					else if ( t.Result is null ) slot.DoneNull = true;
					else slot.Done = new WeakReference<T>( t.Result );
				}
			}, TaskContinuationOptions.ExecuteSynchronously );
			return task;
		}
	}

	public void Clear() => map.Clear();
}

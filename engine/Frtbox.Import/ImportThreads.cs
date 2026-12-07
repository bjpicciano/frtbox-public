namespace Frtbox.Import;

// All but two cores, as the renderer reads: a game's first launch waits on its imports, which would otherwise queue behind read-ahead. FRTBOX_IMPORT_THREADS lowers it on a shared machine.
public static class ImportThreads
{
	public const string Variable = "FRTBOX_IMPORT_THREADS";

	public static int Default { get; } = Math.Max( System.Environment.ProcessorCount - 2, 4 );

	public static int Max { get; } = int.TryParse( System.Environment.GetEnvironmentVariable( Variable ), out var n ) && n > 0 ? Math.Min( n, System.Environment.ProcessorCount ) : Default;

	static readonly SemaphoreSlim gate = new( Max );

	public static async Task<T> RunAsync<T>( Func<T> step, CancellationToken cancel = default )
	{
		await gate.WaitAsync( cancel ).ConfigureAwait( false );
		try
		{
			cancel.ThrowIfCancellationRequested();
			return step();
		}
		finally { gate.Release(); }
	}

	public static T Run<T>( Func<T> step )
	{
		gate.Wait();
		try { return step(); }
		finally { gate.Release(); }
	}
}

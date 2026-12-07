using System;
using System.Threading;

namespace Frtbox.Backend;

internal sealed class BindingSet
{
	public static bool Strict { get; set; } = Environment.GetEnvironmentVariable( "FRTBOX_BACKEND_STRICT" ) == "1";

	// Counters are striped by thread so a hot unimplemented call doesn't bounce one cache line between cores
	const int Stripes = 8;

	public string Ident { get; }
	public BindingInfo[] Bindings { get; }

	internal object[] Providers { get; }

	private readonly long[] unimplemented, dead, faults, emptyResource;
	private readonly int[] seen;
	internal readonly string[] FirstFault;

	public BindingSet( string ident, BindingInfo[] bindings, object[] providers )
	{
		Ident = ident;
		Bindings = bindings;
		Providers = providers;
		unimplemented = new long[bindings.Length * Stripes];
		dead = new long[bindings.Length * Stripes];
		faults = new long[bindings.Length * Stripes];
		emptyResource = new long[bindings.Length * Stripes];
		seen = new int[bindings.Length * 4];
		FirstFault = new string[bindings.Length];
	}

	private int Slot( int id ) => (Environment.CurrentManagedThreadId & (Stripes - 1)) * Bindings.Length + id;

	private long Sum( long[] counts, int id )
	{
		long total = 0;
		for ( int i = 0; i < Stripes; i++ ) total += Volatile.Read( ref counts[i * Bindings.Length + id] );
		return total;
	}

	private bool First( int id, int kind ) => Volatile.Read( ref seen[id * 4 + kind] ) == 0 && Interlocked.Exchange( ref seen[id * 4 + kind], 1 ) == 0;

	public long UnimplementedCalls( int id ) => Sum( unimplemented, id );
	public long DeadObjectCalls( int id ) => Sum( dead, id );
	public long Faults( int id ) => Sum( faults, id );
	public long EmptyResourceCalls( int id ) => Sum( emptyResource, id );

	internal void Reset( int id )
	{
		for ( int i = 0; i < Stripes; i++ )
		{
			int slot = i * Bindings.Length + id;
			unimplemented[slot] = dead[slot] = faults[slot] = emptyResource[slot] = 0;
		}
	}

	public void Unimplemented( int id )
	{
		if ( CallTrace.Enabled ) CallTrace.Record( this, id, Reports.Unimplemented );
		Reports.Changed();
		Interlocked.Increment( ref unimplemented[Slot( id )] );
		if ( First( id, 0 ) && !Runtime.PlayersBuild ) Runtime.Diagnostic( $"unimplemented: {Bindings[id].Name}" );
	}

	public void DeadObject( int id )
	{
		if ( CallTrace.Enabled ) CallTrace.Record( this, id, Reports.DeadObject );
		Reports.Changed();
		Interlocked.Increment( ref dead[Slot( id )] );
		if ( First( id, 1 ) ) Runtime.Log( $"called on a dead or foreign handle: {Bindings[id].Name}" );
		if ( Strict ) throw new DeadHandleException( Bindings[id].Name );
	}

	public void EmptyResource( int id )
	{
		Reports.Changed();
		Interlocked.Increment( ref emptyResource[Slot( id )] );
	}

	public bool Faulted( int id, Exception e )
	{
		if ( e is DeadHandleException ) return true;

		Reports.Changed();
		Interlocked.Increment( ref faults[Slot( id )] );
		if ( First( id, 2 ) )
		{
			FirstFault[id] = $"{e.GetType().Name}: {e.Message}";
			Runtime.Log( $"{Bindings[id].Name} threw {e}" );
		}

		return Strict;
	}
}

internal sealed class DeadHandleException( string member ) : InvalidOperationException( $"{member} was called on a dead or foreign handle" );

internal static class CallTrace
{
	public static readonly bool Enabled = !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "FRTBOX_CALL_TRACE" ) );

	private static System.IO.StreamWriter writer;
	[ThreadStatic] private static BindingSet lastSet;
	[ThreadStatic] private static int lastId;
	[ThreadStatic] private static long lastTime;
	private static int count;

	// Short enough that a loop collapses, long enough apart that the next serial test's first call of the same member is still recorded
	private static readonly long RepeatWindow = System.Diagnostics.Stopwatch.Frequency / 10_000;

	public static void Record( BindingSet set, int id, string problem )
	{
		var now = System.Diagnostics.Stopwatch.GetTimestamp();
		var repeat = lastSet == set && lastId == id && now - lastTime < RepeatWindow;
		lastSet = set;
		lastId = id;
		lastTime = now;
		if ( repeat ) return;

		lock ( typeof( CallTrace ) )
		{
			if ( failed ) return;

			try
			{
				writer ??= Open();
				writer.WriteLine( string.Join( '\t', DateTime.UtcNow.Ticks, Environment.CurrentManagedThreadId, set.Ident, set.Bindings[id].Group, set.Bindings[id].Name, problem ) );
				if ( ++count % 64 == 0 ) writer.Flush();
			}
			catch ( Exception e )
			{
				// A diagnostic must never change what the call returns
				failed = true;
				Runtime.Log( $"call trace stopped: {e.Message}" );
			}
		}
	}

	private static bool failed;

	// One file per process: child processes such as the content worker inherit the variable
	private static System.IO.StreamWriter Open()
	{
		var path = Environment.GetEnvironmentVariable( "FRTBOX_CALL_TRACE" );
		path = System.IO.Path.Combine( System.IO.Path.GetDirectoryName( System.IO.Path.GetFullPath( path ) ), $"{System.IO.Path.GetFileNameWithoutExtension( path )}.{Environment.ProcessId}{System.IO.Path.GetExtension( path )}" );
		var opened = new System.IO.StreamWriter( path, append: true );
		AppDomain.CurrentDomain.ProcessExit += ( _, _ ) => { lock ( typeof( CallTrace ) ) opened.Flush(); };
		return opened;
	}
}

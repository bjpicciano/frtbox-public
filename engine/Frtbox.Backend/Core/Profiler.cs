using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

// The engine's synchronization context records a profiler scope around every blocking wait on its thread, so nothing reachable
// from recording may wait where it sees it: rings use a spin flag, and a call re-entered on a thread is dropped (token 0).
internal sealed unsafe class Profiler : IProfilerStatic
{
	// Matches Profiler.RingCapacity on the managed side.
	const int RingCapacity = 32768;
	const int LabelShift = 16;
	const int MaxScopes = 0xffff;
	const int MaxLabels = 4096;

	// The managed side's NativeEvent: scope 0 ends the token's scope, uint.MaxValue marks lost events.
	[StructLayout( LayoutKind.Sequential )]
	struct Event
	{
		public ulong Ticks, Token;
		public uint Scope, Session;
	}

	// The managed side's NativeThread.
	[StructLayout( LayoutKind.Sequential )]
	struct ThreadInfo
	{
		public ulong Id, Key;
		public fixed byte Name[64];
	}

	sealed class Ring
	{
		public readonly Event[] Events = new Event[RingCapacity];
		public int Busy;
		public int Head, Count;
		public bool Lost;
		public ulong Key, Id;
		public string Name;
		public Thread Thread;
	}

	static readonly object Sync = new();
	static readonly List<Ring> slots = [];
	static readonly List<(string Name, string File, int Line)> scopes = [default];
	static readonly List<string> labels = [null];
	static readonly Dictionary<string, uint> labelIds = new( StringComparer.Ordinal );

	[ThreadStatic] static Ring current;

	[ThreadStatic] static bool inside;

	static void Acquire( Ring ring )
	{
		if ( Interlocked.CompareExchange( ref ring.Busy, 1, 0 ) == 0 ) return;
		var spinner = new SpinWait();
		// Never sleep(1): yielding is enough, and a drain holds the ring only for a copy
		while ( Interlocked.CompareExchange( ref ring.Busy, 1, 0 ) != 0 ) spinner.SpinOnce( sleep1Threshold: -1 );
	}

	static void Release( Ring ring ) => Volatile.Write( ref ring.Busy, 0 );

	static int activeSessions;
	static uint session;
	static long tokens;
	static long dropped;
	static ulong nextKey;

	uint IProfilerStatic.RegisterScope( string name, string file, int line )
	{
		if ( inside ) return 0;
		inside = true;
		try
		{
			lock ( Sync )
			{
				if ( scopes.Count > MaxScopes ) return 0;
				scopes.Add( (name, file, line) );
				return (uint)(scopes.Count - 1);
			}
		}
		finally
		{
			inside = false;
		}
	}

	string IProfilerStatic.GetScopeName( uint scope ) { lock ( Sync ) return scope < scopes.Count ? scopes[(int)scope].Name : null; }
	string IProfilerStatic.GetScopeFile( uint scope ) { lock ( Sync ) return scope < scopes.Count ? scopes[(int)scope].File : null; }
	int IProfilerStatic.GetScopeLine( uint scope ) { lock ( Sync ) return scope < scopes.Count ? scopes[(int)scope].Line : 0; }

	uint IProfilerStatic.Label( string text )
	{
		if ( string.IsNullOrEmpty( text ) || inside ) return 0;
		inside = true;
		try
		{
			text = Truncate( text, 63 );
			lock ( Sync )
			{
				if ( labelIds.TryGetValue( text, out var id ) ) return id;
				if ( labels.Count >= MaxLabels ) return 0;

				id = (uint)labels.Count;
				labels.Add( text );
				labelIds[text] = id;
				return id;
			}
		}
		finally
		{
			inside = false;
		}
	}

	static string Truncate( string text, int bytes )
	{
		if ( Encoding.UTF8.GetByteCount( text ) <= bytes ) return text;

		int length = 0, used = 0;
		while ( length < text.Length )
		{
			int step = char.IsSurrogatePair( text, length ) ? 2 : 1;
			int size = Encoding.UTF8.GetByteCount( text.AsSpan( length, step ) );
			if ( used + size > bytes ) break;
			used += size;
			length += step;
		}

		return text[..length];
	}

	string IProfilerStatic.GetLabel( uint label ) { lock ( Sync ) return label < labels.Count ? labels[(int)label] : null; }

	bool IProfilerStatic.AttachThread()
	{
		if ( current is not null ) return true;
		if ( inside ) return false;
		inside = true;
		try
		{
			return Attach() is not null;
		}
		finally
		{
			inside = false;
		}
	}

	static Ring Attach()
	{
		if ( current is not null ) return current;

		lock ( Sync )
		{
			var thread = Thread.CurrentThread;
			current = new Ring { Key = ++nextKey, Id = OsThread.CurrentId, Name = thread.Name, Thread = thread };

			int free = slots.IndexOf( null );
			if ( free >= 0 ) slots[free] = current;
			else slots.Add( current );
		}

		return current;
	}

	bool IProfilerStatic.ScopesActive() => Volatile.Read( ref activeSessions ) > 0;

	uint IProfilerStatic.Start()
	{
		lock ( Sync )
		{
			activeSessions++;
			return ++session;
		}
	}

	void IProfilerStatic.Stop()
	{
		lock ( Sync )
		{
			if ( activeSessions > 0 ) activeSessions--;
		}
	}

	static bool Record( uint scope, ulong token )
	{
		if ( inside ) return false;
		inside = true;
		try
		{
			var ring = Attach();
			var e = new Event { Ticks = (ulong)Stopwatch.GetTimestamp(), Token = token, Scope = scope, Session = Volatile.Read( ref session ) };

			Acquire( ring );
			try
			{
				// After a gap the next event is preceded by a marker, so the reader closes what was open across it
				int needed = ring.Lost ? 2 : 1;
				if ( ring.Count + needed > RingCapacity )
				{
					ring.Lost = true;
					Interlocked.Increment( ref dropped );
					return true;
				}

				if ( ring.Lost )
				{
					Push( ring, new Event { Ticks = e.Ticks, Scope = uint.MaxValue, Session = e.Session } );
					ring.Lost = false;
				}

				Push( ring, e );
				return true;
			}
			finally
			{
				Release( ring );
			}
		}
		finally
		{
			inside = false;
		}
	}

	static void Push( Ring ring, Event e )
	{
		ring.Events[(ring.Head + ring.Count) % RingCapacity] = e;
		ring.Count++;
	}

	ulong IProfilerStatic.Begin( uint scope, uint label )
	{
		var token = (ulong)Interlocked.Increment( ref tokens );
		return Record( (scope & 0xffff) | (label << LabelShift), token ) ? token : 0;
	}

	void IProfilerStatic.End( ulong token )
	{
		if ( token == 0 ) return;
		Record( 0, token );
	}

	ulong IProfilerStatic.Now() => (ulong)Stopwatch.GetTimestamp();
	ulong IProfilerStatic.ThreadId() => OsThread.CurrentId;
	ulong IProfilerStatic.Frequency() => (ulong)Stopwatch.Frequency;
	ulong IProfilerStatic.DroppedEvents() => (ulong)Interlocked.Read( ref dropped );
	int IProfilerStatic.ThreadSlots() { lock ( Sync ) return slots.Count; }

	// For tests.
	internal static IDisposable HoldRing( Thread thread )
	{
		Ring ring;
		lock ( Sync ) ring = slots.Find( r => r?.Thread == thread );
		if ( ring is null ) return null;
		Acquire( ring );
		return new Held( () => Release( ring ) );
	}

	sealed class Held( Action release ) : IDisposable
	{
		public void Dispose() => release();
	}

	int IProfilerStatic.Drain( int slot, IntPtr events, int capacity, IntPtr threadInfo )
	{
		Ring ring;
		lock ( Sync )
		{
			if ( (uint)slot >= (uint)slots.Count || (ring = slots[slot]) is null ) return 0;
		}

		int count;
		bool emptied;
		Acquire( ring );
		try
		{
			count = Math.Min( ring.Count, Math.Max( capacity, 0 ) );
			var dst = (Event*)events;
			for ( int i = 0; i < count; i++ ) dst[i] = ring.Events[(ring.Head + i) % RingCapacity];
			ring.Head = (ring.Head + count) % RingCapacity;
			ring.Count -= count;
			emptied = ring.Count == 0;
		}
		finally
		{
			Release( ring );
		}

		if ( emptied && !ring.Thread.IsAlive )
		{
			lock ( Sync ) if ( slot < slots.Count && slots[slot] == ring ) slots[slot] = null;
		}

		if ( threadInfo != IntPtr.Zero )
		{
			var info = (ThreadInfo*)threadInfo;
			info->Id = ring.Id;
			info->Key = ring.Key;
			var name = Encoding.UTF8.GetBytes( ring.Name ?? "" );
			int n = Math.Min( name.Length, 63 );
			for ( int i = 0; i < n; i++ ) info->Name[i] = name[i];
			info->Name[n] = 0;
		}

		return count;
	}
}

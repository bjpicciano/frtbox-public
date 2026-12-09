using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Frtbox.Box3D;

namespace Frtbox.Backend.Physics;

internal static unsafe class Box3DRuntime
{
	static int state; // 0 not tried, 1 loaded, -1 failed
	static string failure;

	public static bool Ensure()
	{
		if ( Volatile.Read( ref state ) != 0 ) return state > 0;
		lock ( typeof( Box3DRuntime ) )
		{
			if ( state != 0 ) return state > 0;
			if ( !Box3DLibrary.Load( out failure ) )
			{
				state = -1;
				Runtime.Log( $"Physics: {failure}; worlds keep their state but nothing simulates" );
				return false;
			}

			B3.b3SetLengthUnitsPerMeter( Units.InchesPerMetre );
			B3.b3SetAssertFcn( &OnAssert );
			Runtime.Diagnostic( $"Physics: Box3D {Box3DLibrary.Version}, {PhysicsWorkers.Count} workers" );
			Volatile.Write( ref state, 1 );
			return true;
		}
	}

	public static bool IsLoaded => Volatile.Read( ref state ) > 0;

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static int OnAssert( byte* condition, byte* file, int line )
	{
		Runtime.Log( $"Box3D assert: {Marshal.PtrToStringUTF8( (nint)condition )} ({Marshal.PtrToStringUTF8( (nint)file )}:{line})" );
		return 0; // carry on rather than break into a debugger
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static b3Vec3 V( in Vector3 v ) => new() { x = v.x, y = v.y, z = v.z };

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static Vector3 V( in b3Vec3 v ) => new( v.x, v.y, v.z );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static b3Quat Q( in Rotation r ) => new() { v = new b3Vec3 { x = r.x, y = r.y, z = r.z }, s = r.w };

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static Rotation Q( in b3Quat q ) => new( q.v.x, q.v.y, q.v.z, q.s );

	public static b3Transform T( in Transform t ) => new() { p = V( t.Position ), q = Q( t.Rotation ) };

	public static b3Transform T( in Vector3 position, in Rotation rotation ) => new() { p = V( position ), q = Q( rotation ) };

	public static Transform T( in b3Transform t ) => new( V( t.p ), Q( t.q ) );

	public static readonly b3Vec3 One = new() { x = 1, y = 1, z = 1 };

	public static bool Same( in b3ShapeId a, in b3ShapeId b ) => a.index1 == b.index1 && a.world0 == b.world0 && a.generation == b.generation;

	public static void UseWorkers( ref b3WorldDef def )
	{
		if ( PhysicsWorkers.Count <= 1 ) return;
		PhysicsWorkers.Start();
		def.workerCount = (uint)PhysicsWorkers.Count;
		def.enqueueTask = &Enqueue;
		def.finishTask = &Finish;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void* Enqueue( delegate* unmanaged[Cdecl]< void*, void > task, void* taskContext, void* userContext, byte* name ) => PhysicsWorkers.Enqueue( task, taskContext );

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static void Finish( void* userTask, void* userContext ) => PhysicsWorkers.Finish( userTask );
}

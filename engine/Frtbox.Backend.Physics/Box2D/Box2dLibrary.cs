using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Box2D's structs cross as upstream declares them (Box2D's layout, one-byte bools): a new Box2D pin must keep their layout
[assembly: DisableRuntimeMarshalling]

namespace Frtbox.Backend.Physics.Box2D;

internal static unsafe class Box2dLibrary
{
	public const string Name = "box2d";

	public const string LibraryPathVariable = "FRTBOX_BOX2D_LIBRARY";

	static readonly object gate = new();

	// Box2D claims and frees a world-table slot without a lock, and 2D worlds are made and destroyed on many threads at once
	internal static readonly object WorldTable = new();

	static int fullLogged;

	internal static b2WorldId Created( b2WorldId id )
	{
		if ( id.index1 == 0 && Interlocked.Exchange( ref fullLogged, 1 ) == 0 )
			Runtime.Log( "Physics 2D: Box2D has no room for another world (B2_MAX_WORLDS); worlds past it simulate nothing until others are deleted" );
		return id;
	}

	static void*[] functions;
	static int state;

	public static void* Function( int index )
	{
		if ( Volatile.Read( ref state ) == 0 ) Load();
		return functions is { } f ? f[index] : null;
	}

	static void Load()
	{
		lock ( gate )
		{
			if ( state != 0 ) return;
			var path = Environment.GetEnvironmentVariable( LibraryPathVariable );
			nint handle;
			var loaded = !string.IsNullOrEmpty( path )
				? NativeLibrary.TryLoad( path, out handle )
				// By name, then from the engine's native folder by path: only Windows has that folder on its search path
				: NativeLibrary.TryLoad( Name, typeof( Box2dLibrary ).Assembly, null, out handle )
					|| NativeLibrary.TryLoad( System.IO.Path.GetFullPath( System.IO.Path.Combine( NetCore.NativeDllPath, Sandbox.Interop.GetNativeLibraryName( Name ) ) ), out handle );
			if ( !loaded )
			{
				Runtime.Log( !string.IsNullOrEmpty( path )
					? $"Physics 2D: Box2D at {path} ({LibraryPathVariable}) could not be loaded; 2D physics answers defaults"
					: $"Physics 2D: Box2D is not in the native folder {NetCore.NativeDllPath} (python engine/Tools/NativeDeps/nativedeps.py fetch box2d --stage <it>); 2D physics answers defaults" );
				Volatile.Write( ref state, -1 );
				return;
			}

			var names = Box2dForwarding.Names;
			var table = new void*[names.Length];
			var missing = new List<string>();
			for ( int i = 0; i < names.Length; i++ )
			{
				if ( NativeLibrary.TryGetExport( handle, names[i], out var export ) ) table[i] = (void*)export;
				else missing.Add( names[i] );
			}

			if ( missing.Count > 0 ) Runtime.Log( $"Physics 2D: Box2D lacks {string.Join( ", ", missing )}; those calls answer defaults" );
			functions = table;
			Volatile.Write( ref state, 1 );
		}
	}
}

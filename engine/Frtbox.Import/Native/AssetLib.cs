using System.Reflection;
using System.Runtime.InteropServices;

namespace Frtbox.Import.Native;

// Built and staged by engine/Tools/NativeDeps/nativedeps.py.
public static class AssetLib
{
	const string Name = "frtbox_assetlib";

	public const string LibraryPathVariable = "FRTBOX_ASSETLIB_LIBRARY";

	public const int RequiredAbi = 4;

	static readonly object gate = new();
	static nint handle;
	static bool resolverSet;

	public static string FileName => OperatingSystem.IsWindows() ? "frtbox_assetlib.dll" : "libfrtbox_assetlib.so";

	public static string? TryLocate()
	{
		var env = Environment.GetEnvironmentVariable( LibraryPathVariable );
		if ( !string.IsNullOrEmpty( env ) ) return File.Exists( env ) ? Path.GetFullPath( env ) : null;
		var native = OperatingSystem.IsWindows() ? "win64" : OperatingSystem.IsMacOS() ? "osxarm64" : "linuxsteamrt64";
		var local = Path.Combine( AppContext.BaseDirectory, FileName );
		if ( File.Exists( local ) ) return local;
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			foreach ( var candidate in new[] { Path.Combine( dir.FullName, native, FileName ), Path.Combine( dir.FullName, "game", "bin", native, FileName ) } )
				if ( File.Exists( candidate ) ) return candidate;
		}
		return null;
	}

	public static bool IsAvailable => handle != 0 || TryLocate() is not null;

	public static unsafe void EnsureLoaded()
	{
		if ( handle != 0 ) return;
		lock ( gate )
		{
			if ( handle != 0 ) return;
			var path = TryLocate() ?? throw new DllNotFoundException( $"{FileName} isn't staged: run python engine/Tools/NativeDeps/nativedeps.py fetch all --stage game/bin/win64" );
			// Loaded by its full path first: the imports below then bind to it by name even where the host has set this
			// assembly's resolver already (the engine resolves its assemblies' native libraries itself)
			var loaded = NativeLibrary.Load( path );
			// A library staged by an older build lacks exports this one calls: refused here with what to do, rather than an
			// EntryPointNotFoundException from the middle of an import
			int abi = NativeLibrary.TryGetExport( loaded, "frt_assetlib_abi", out var export ) ? ((delegate* unmanaged[Cdecl]< int >)export)() : 0;
			if ( abi < RequiredAbi )
			{
				NativeLibrary.Free( loaded );
				throw new DllNotFoundException( $"{path} is an older {FileName} (ABI {abi}) than this build needs ({RequiredAbi}): build again (SboxBuild build), or run python engine/Tools/NativeDeps/nativedeps.py fetch all --stage game/bin/win64" );
			}
			handle = loaded;
			if ( !resolverSet )
			{
				resolverSet = true;
				try { NativeLibrary.SetDllImportResolver( typeof( AssetLib ).Assembly, Resolve ); }
				catch ( InvalidOperationException ) { }
			}
		}
	}

	static nint Resolve( string library, Assembly assembly, DllImportSearchPath? searchPath )
	{
		if ( library != Name ) return 0;
		EnsureLoaded();
		return handle;
	}

	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe nint frt_fbx_load( byte* data, nuint size, byte* error, nuint errorSize );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern void frt_fbx_free( nint fbx );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern double frt_fbx_unit_meters( nint fbx );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern double frt_fbx_frame_rate( nint fbx );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_node_count( nint fbx );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern nint frt_fbx_node_name( nint fbx, int node );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_node_parent( nint fbx, int node );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_node_is_bone( nint fbx, int node );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_node_is_skin_bone( nint fbx, int node );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_node_local( nint fbx, int node, float* out12 );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_node_world( nint fbx, int node, float* out12 );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_surface_count( nint fbx );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_info( nint fbx, int surface, int* out8 );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern nint frt_fbx_surface_material( nint fbx, int surface );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_positions( nint fbx, int surface, float* @out );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_normals( nint fbx, int surface, float* @out );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_tangents( nint fbx, int surface, float* @out );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_uvs( nint fbx, int surface, int set, float* @out );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_colors( nint fbx, int surface, float* @out );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_skin( nint fbx, int surface, int* bones, float* weights );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_indices( nint fbx, int surface, int* @out );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_surface_morph_count( nint fbx, int surface );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern nint frt_fbx_surface_morph_name( nint fbx, int surface, int morph );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern double frt_fbx_surface_morph_weight( nint fbx, int surface, int morph );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_morph_info( nint fbx, int surface, int morph, int* out3 );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_surface_morph_deltas( nint fbx, int surface, int morph, int* vertices, float* positions, float* normals );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_node_polygons_info( nint fbx, int node, int* out7 );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern nint frt_fbx_node_polygon_material( nint fbx, int node, int index );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_node_polygons( nint fbx, int node, float* positions, int* faceSizes, int* faceMaterials, int* indices, float* uvs, float* normals, float* colors );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_take_count( nint fbx );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern nint frt_fbx_take_name( nint fbx, int take );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern void frt_fbx_take_range( nint fbx, int take, out double begin, out double end );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern int frt_fbx_take_animates( nint fbx, int take, int node );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_fbx_sample( nint fbx, int take, int node, double time, float* out10 );

	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe int frt_tangents( float* positions, float* normals, float* uvs, int* indices, int indexCount, float* tangents );

	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void* frt_image_load( byte* data, int size, out int width, out int height, out int channels, out int isFloat, byte* error, int errorSize );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe void frt_image_free( void* pixels );

	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe int frt_bc7_encode( byte* rgba, int width, int height, int perceptual, byte* blocks );
	[DllImport( Name, CallingConvention = CallingConvention.Cdecl )] internal static extern unsafe int frt_bc7_decode( byte* blocks, int width, int height, byte* rgba );

	internal static string Utf8( nint text ) => text == 0 ? "" : Marshal.PtrToStringUTF8( text ) ?? "";
}

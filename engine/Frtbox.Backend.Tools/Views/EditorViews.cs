using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Tools.Views;

// Qt's thread, which is the engine's main thread.
internal static unsafe class EditorViews
{
	static readonly Sandbox.Diagnostics.Logger log = new( "EditorViews" );

	static delegate* unmanaged< IntPtr, int*, int*, int > attach;
	static delegate* unmanaged< IntPtr, byte*, int, int, int > present;
	static delegate* unmanaged< IntPtr, int*, int*, double*, double*, int > stats;
	static delegate* unmanaged< IntPtr, char*, int*, int*, int > grab;
	static delegate* unmanaged< IntPtr, int*, int*, uint*, int, int > pixelsOf;

	static readonly Dictionary<IntPtr, double> lastReadMs = [];

	static IntPtr library;

	public static long Frame { get; set; }

	static readonly Dictionary<IntPtr, (int Width, int Height)> sizes = [];

	public static bool Install( IntPtr glue )
	{
		library = glue;
		if ( !NativeLibrary.TryGetExport( glue, "frtbox_qtglue_set_view_host", out var setHost )
			|| !NativeLibrary.TryGetExport( glue, "frtbox_qtglue_view_attach", out var attachFn )
			|| !NativeLibrary.TryGetExport( glue, "frtbox_qtglue_view_present", out var presentFn ) )
		{
			log.Warning( "The Qt glue paints no views from pixels: views without a native window stay blank" );
			return false;
		}

		attach = (delegate* unmanaged< IntPtr, int*, int*, int >)attachFn;
		present = (delegate* unmanaged< IntPtr, byte*, int, int, int >)presentFn;
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_view_stats", out var statsFn ) ) stats = (delegate* unmanaged< IntPtr, int*, int*, double*, double*, int >)statsFn;
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_view_grab", out var grabFn ) ) grab = (delegate* unmanaged< IntPtr, char*, int*, int*, int >)grabFn;
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_test_grab", out var pixelsFn ) ) pixelsOf = (delegate* unmanaged< IntPtr, int*, int*, uint*, int, int >)pixelsFn;

		((delegate* unmanaged< delegate* unmanaged< IntPtr, int, int, void >, delegate* unmanaged< IntPtr, void >, void >)setHost)( &Resized, &Destroyed );
		return true;
	}

	public static void PaintWidgetsWhereOffscreen( IntPtr glue )
	{
		if ( attach is null || !NativeLibrary.TryGetExport( glue, "frtbox_qtglue_test_platform_name", out var platformFn ) ) return;
		var platform = Marshal.PtrToStringUTF8( ((delegate* unmanaged< IntPtr >)platformFn)() );
		if ( platform != "offscreen" ) return;
		Editor.WidgetWindows.Painter = new Painter();
		// No HWND under any widget for SDL to adopt: the play widget's input comes from Qt (PlayWidgetInput's automation platform)
		Sandbox.Engine.QtSdlBridge.Disabled = true;
		log.Info( "Editor views are painted from pixels (Qt's offscreen platform has no native windows)" );
	}

	sealed class Painter : Editor.WidgetWindows.IPainter
	{
		public bool Attach( IntPtr widget ) => EditorViews.Attach( widget ) is not null;
		public void Paint( IntPtr widget, ReadOnlySpan<byte> rgba, int width, int height, double readMs )
		{
			lastReadMs[widget] = readMs;
			Present( widget, rgba, width, height );
		}
	}

	public static void Uninstall( IntPtr glue )
	{
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_set_view_host", out var setHost ) )
			((delegate* unmanaged< IntPtr, IntPtr, void >)setHost)( 0, 0 );
		attach = null;
		present = null;
		if ( Editor.WidgetWindows.Painter is Painter ) Editor.WidgetWindows.Painter = null;
		sizes.Clear();
		lastReadMs.Clear();
	}

	public static (int Width, int Height)? Attach( IntPtr widget )
	{
		if ( attach is null || widget == IntPtr.Zero ) return null;
		int width, height;
		if ( attach( widget, &width, &height ) == 0 ) return null;
		return sizes[widget] = (width, height);
	}

	public static (int Width, int Height)? SizeOf( IntPtr widget ) => sizes.TryGetValue( widget, out var s ) ? s : null;

	// RGBA8 rows, tightly packed, top first.
	public static bool Present( IntPtr widget, ReadOnlySpan<byte> rgba, int width, int height )
	{
		if ( present is null || rgba.Length < width * height * 4 ) return false;
		fixed ( byte* p = rgba ) return present( widget, p, width, height ) != 0;
	}

	[UnmanagedCallersOnly]
	static void Resized( IntPtr widget, int width, int height )
	{
		if ( sizes.ContainsKey( widget ) ) sizes[widget] = (width, height);
	}

	[UnmanagedCallersOnly]
	static void Destroyed( IntPtr widget )
	{
		sizes.Remove( widget );
		lastReadMs.Remove( widget );
	}

	// For tests.
	internal static Dictionary<string, object> Desktop()
	{
		if ( library == IntPtr.Zero ) return null;
		var glue = library;
		var platform = NativeLibrary.TryGetExport( glue, "frtbox_qtglue_test_platform_name", out var platformFn ) ? Marshal.PtrToStringUTF8( ((delegate* unmanaged< IntPtr >)platformFn)() ) : null;
		var result = new Dictionary<string, object> { ["platform"] = platform, ["quiet"] = false, ["refused"] = 0, ["parked"] = 0, ["active"] = 0L, ["focus"] = 0L };
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_desktop_stats", out var statsFn ) )
		{
			int refused, parked;
			IntPtr active, focus;
			result["quiet"] = ((delegate* unmanaged< int*, int*, IntPtr*, IntPtr*, int >)statsFn)( &refused, &parked, &active, &focus ) != 0;
			result["refused"] = refused;
			result["parked"] = parked;
			result["active"] = (long)active;
			result["focus"] = (long)focus;
		}
		return result;
	}

	// For tests and benchmarks.
	internal static Dictionary<string, double> Stats( IntPtr widget )
	{
		if ( stats is null || !sizes.TryGetValue( widget, out var size ) ) return null;
		int presents, paints;
		double presentMs, paintMs;
		if ( stats( widget, &presents, &paints, &presentMs, &paintMs ) == 0 ) return null;
		return new()
		{
			["width"] = size.Width,
			["height"] = size.Height,
			["frame"] = Frame,
			["readbacks"] = presents,
			["readbackMs"] = lastReadMs.GetValueOrDefault( widget ),
			["paints"] = paints,
			["presentMs"] = presentMs,
			["paintMs"] = paintMs,
		};
	}

	// For tests. Distinct colours are counted at 5 bits a channel.
	internal static Dictionary<string, object> Grab( IntPtr widget, string path )
	{
		if ( grab is null || pixelsOf is null || widget == IntPtr.Zero ) return null;
		int width, height;
		int count = pixelsOf( widget, &width, &height, null, 0 );
		if ( count <= 0 ) return null;
		var pixels = new uint[count];
		fixed ( uint* p = pixels ) pixelsOf( widget, &width, &height, p, count );

		var colours = new Dictionary<uint, int>();
		foreach ( var argb in pixels )
		{
			uint key = (argb >> 3) & 0x1f1f1f;
			colours[key] = colours.GetValueOrDefault( key ) + 1;
		}
		int most = 0;
		foreach ( var n in colours.Values ) most = Math.Max( most, n );

		bool saved;
		fixed ( char* p = path ) saved = grab( widget, p, &width, &height ) != 0;
		return new() { ["width"] = width, ["height"] = height, ["colours"] = colours.Count, ["dominant"] = (double)most / count, ["saved"] = saved };
	}
}

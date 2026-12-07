using System;
using System.Runtime.InteropServices;

namespace Editor;

// Where widgets have no native window (Qt's offscreen platform), frames are drawn offscreen and Painter paints them into the widget from their pixels.
internal static class WidgetWindows
{
	internal interface IPainter
	{
		bool Attach( IntPtr widget );

		// RGBA8 rows, tightly packed, top first; main thread
		void Paint( IntPtr widget, ReadOnlySpan<byte> rgba, int width, int height, double readMs );
	}

	internal static IPainter Painter { get; set; }

	internal static BorealisVulkanWindow Create( Widget widget, Vector2 pixelSize )
	{
		var backend = (BorealisVulkanRenderBackend)RenderBackend.Default;
		IntPtr qwidget = widget._widget;
		if ( Painter is not { } painter || !painter.Attach( qwidget ) )
			return BorealisVulkanWindow.FromNativeWindow( backend, widget._widget.winId(), pixelSize, vsync: false );

		var window = BorealisVulkanWindow.Offscreen( backend, pixelSize );
		window.Presented = w => Paint( backend, w, qwidget );
		return window;
	}

	// Read back where it was presented (the render thread's without waiting), painted on the main thread
	static void Paint( BorealisVulkanRenderBackend backend, BorealisVulkanWindow window, IntPtr widget )
	{
		if ( window.Target is not { } target ) return;
		var started = System.Diagnostics.Stopwatch.GetTimestamp();
		var pixels = backend.ReadPixels( target );
		var readMs = System.Diagnostics.Stopwatch.GetElapsedTime( started ).TotalMilliseconds;
		int width = target.Width, height = target.Height;
		if ( ThreadSafe.IsMainThread ) Painter?.Paint( widget, MemoryMarshal.AsBytes( pixels.AsSpan() ), width, height, readMs );
		else MainThread.Queue( () => Painter?.Paint( widget, MemoryMarshal.AsBytes( pixels.AsSpan() ), width, height, readMs ) );
	}
}

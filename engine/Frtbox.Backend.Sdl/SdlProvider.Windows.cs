using System.Diagnostics;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Sdl;

internal sealed unsafe partial class SdlProvider
{
	const ulong NotFocusable = 0x0000000080000000;
	// SDL_WINDOW_UTILITY: a tool window (WS_EX_TOOLWINDOW on Windows), with no taskbar button or Alt-Tab entry
	const ulong Utility = 0x0000000000020000;
	const uint PixelFormatRgba32 = 0x16762004; // SDL_PIXELFORMAT_ABGR8888: bytes R, G, B, A on little-endian
	const int Offscreen = -32000;

	// The slots of the calls only this part makes; the pass-throughs' share their names (SdlProvider.Calls.cs)
	static nint createWindowWithProperties, createPopupWindow, destroyWindow, getNumberProperty, showWindow, raiseWindow, setWindowPosition,
		setWindowFullscreen, maximizeWindow, getWindowSurface, mapSurfaceRgba, fillSurfaceRect, updateWindowSurface, blitSurface,
		free, delayPrecise, setClipboardText, getClipboardText, hasClipboardText, captureMouse, warpMouseInWindow,
		setWindowRelativeMouseMode, showOpenFolderDialog, showOpenFileDialog, showSaveFileDialog;

	static readonly HashSet<string> told = [];
	static string privateClipboard;

	internal static readonly List<nint> Windows = [];

	static void TellOnce( string what )
	{
		lock ( told )
		{
			if ( !told.Add( what ) ) return;
		}

		Console.WriteLine( $"Frtbox.Backend.Sdl: {what}" );
	}

	static uint Props() => ((delegate* unmanaged< uint >)Api.Get( ref createProperties, "SDL_CreateProperties" ))();
	static void Free( uint props ) => ((delegate* unmanaged< uint, void >)Api.Get( ref destroyProperties, "SDL_DestroyProperties" ))( props );

	static void SetNumber( uint props, string name, long value )
	{
		using var key = new Utf8( name );
		((delegate* unmanaged< uint, byte*, long, byte >)Api.Get( ref setNumberProperty, "SDL_SetNumberProperty" ))( props, key.Pointer, value );
	}

	static long GetNumber( uint props, string name, long fallback )
	{
		using var key = new Utf8( name );
		return ((delegate* unmanaged< uint, byte*, long, long >)Api.Get( ref getNumberProperty, "SDL_GetNumberProperty" ))( props, key.Pointer, fallback );
	}

	static void SetString( uint props, string name, string value )
	{
		using var key = new Utf8( name );
		using var text = new Utf8( value );
		((delegate* unmanaged< uint, byte*, byte*, byte >)Api.Get( ref setStringProperty, "SDL_SetStringProperty" ))( props, key.Pointer, text.Pointer );
	}

	static nint Create( uint props )
	{
		if ( Hosting.Offscreen )
		{
			SetNumber( props, "SDL.window.create.flags", GetNumber( props, "SDL.window.create.flags", 0 ) | unchecked((long)(NotFocusable | Utility)) );
			SetNumber( props, "SDL.window.create.x", Offscreen );
			SetNumber( props, "SDL.window.create.y", Offscreen );
		}

		var window = ((delegate* unmanaged< uint, nint >)Api.Get( ref createWindowWithProperties, "SDL_CreateWindowWithProperties" ))( props );
		if ( window != 0 ) lock ( Windows ) Windows.Add( window );
		return window;
	}

	static nint Create( string title, int width, int height, NativeEngine.Sdl.WindowFlags flags )
	{
		var props = Props();
		try
		{
			SetString( props, "SDL.window.create.title", title );
			SetNumber( props, "SDL.window.create.width", width );
			SetNumber( props, "SDL.window.create.height", height );
			SetNumber( props, "SDL.window.create.flags", unchecked((long)(ulong)flags) );
			return Create( props );
		}
		finally
		{
			Free( props );
		}
	}

	IntPtr ISdlStatic.CreateWindow( string title, int width, int height, NativeEngine.Sdl.WindowFlags flags ) => Create( title, width, height, flags );

	IntPtr ISdlStatic.CreateStartupWindow( string title, int width, int height, NativeEngine.Sdl.WindowFlags flags ) => Create( title, width, height, flags );

	IntPtr ISdlStatic.CreateWindowWithProperties( uint props ) => Create( props );

	IntPtr ISdlStatic.CreatePopupWindow( IntPtr parent, int x, int y, int width, int height, NativeEngine.Sdl.WindowFlags flags )
	{
		var made = (ulong)flags | (Hosting.Offscreen ? NotFocusable : 0);
		var window = ((delegate* unmanaged< nint, int, int, int, int, ulong, nint >)Api.Get( ref createPopupWindow, "SDL_CreatePopupWindow" ))( parent, x, y, width, height, made );
		if ( window != 0 ) lock ( Windows ) Windows.Add( window );
		return window;
	}

	void ISdlStatic.DestroyWindow( IntPtr window )
	{
		lock ( Windows ) Windows.Remove( window );
		lock ( offscreenRelative ) offscreenRelative.Remove( window );
		((delegate* unmanaged< nint, void >)Api.Get( ref destroyWindow, "SDL_DestroyWindow" ))( window );
	}

	bool ISdlStatic.ShowWindow( IntPtr window ) => ((delegate* unmanaged< nint, byte >)Api.Get( ref showWindow, "SDL_ShowWindow" ))( window ) != 0;

	bool ISdlStatic.RaiseWindow( IntPtr window ) => Hosting.Offscreen || ((delegate* unmanaged< nint, byte >)Api.Get( ref raiseWindow, "SDL_RaiseWindow" ))( window ) != 0;

	bool ISdlStatic.SetWindowPosition( IntPtr window, int x, int y ) => Hosting.Offscreen || ((delegate* unmanaged< nint, int, int, byte >)Api.Get( ref setWindowPosition, "SDL_SetWindowPosition" ))( window, x, y ) != 0;

	bool ISdlStatic.SetWindowFullscreen( IntPtr window, bool fullscreen ) => Hosting.Offscreen || ((delegate* unmanaged< nint, byte, byte >)Api.Get( ref setWindowFullscreen, "SDL_SetWindowFullscreen" ))( window, (byte)(fullscreen ? 1 : 0) ) != 0;

	bool ISdlStatic.MaximizeWindow( IntPtr window ) => Hosting.Offscreen || ((delegate* unmanaged< nint, byte >)Api.Get( ref maximizeWindow, "SDL_MaximizeWindow" ))( window ) != 0;

	bool ISdlStatic.CaptureMouse( bool capture ) => Hosting.Offscreen || ((delegate* unmanaged< byte, byte >)Api.Get( ref captureMouse, "SDL_CaptureMouse" ))( (byte)(capture ? 1 : 0) ) != 0;

	void ISdlStatic.WarpMouseInWindow( IntPtr window, float x, float y )
	{
		if ( !Hosting.Offscreen ) ((delegate* unmanaged< nint, float, float, void >)Api.Get( ref warpMouseInWindow, "SDL_WarpMouseInWindow" ))( window, x, y );
	}

	// Off screen the desktop's cursor isn't ours to capture, but the engine takes motion as a captured mouse's only while SDL says the window has it: the mode is kept per window here
	static readonly HashSet<nint> offscreenRelative = [];

	internal static bool OffscreenRelative( nint window )
	{
		lock ( offscreenRelative ) return offscreenRelative.Contains( window );
	}

	bool ISdlStatic.SetWindowRelativeMouseMode( IntPtr window, bool relative )
	{
		if ( Hosting.Offscreen )
		{
			lock ( offscreenRelative )
			{
				if ( relative ) offscreenRelative.Add( window );
				else offscreenRelative.Remove( window );
			}
			return true;
		}

		return ((delegate* unmanaged< nint, byte, byte >)Api.Get( ref setWindowRelativeMouseMode, "SDL_SetWindowRelativeMouseMode" ))( window, (byte)(relative ? 1 : 0) ) != 0;
	}

	bool ISdlStatic.SetClipboardText( string text )
	{
		if ( Hosting.Offscreen )
		{
			privateClipboard = text;
			return true;
		}

		using var utf8 = new Utf8( text );
		return ((delegate* unmanaged< byte*, byte >)Api.Get( ref setClipboardText, "SDL_SetClipboardText" ))( utf8.Pointer ) != 0;
	}

	string ISdlStatic.GetClipboardText()
	{
		if ( Hosting.Offscreen ) return privateClipboard ?? "";

		// SDL_GetClipboardText's memory is the caller's to SDL_free
		var text = ((delegate* unmanaged< nint >)Api.Get( ref getClipboardText, "SDL_GetClipboardText" ))();
		if ( text == IntPtr.Zero ) return "";
		try
		{
			return Marshal.PtrToStringUTF8( text ) ?? "";
		}
		finally
		{
			((delegate* unmanaged< nint, void >)Api.Get( ref free, "SDL_free" ))( text );
		}
	}

	bool ISdlStatic.HasClipboardText() => Hosting.Offscreen ? !string.IsNullOrEmpty( privateClipboard ) : ((delegate* unmanaged< byte >)Api.Get( ref hasClipboardText, "SDL_HasClipboardText" ))() != 0;

	void ISdlStatic.Free( IntPtr mem ) => ((delegate* unmanaged< nint, void >)Api.Get( ref free, "SDL_free" ))( mem );

	static nint hasClipboardData, getClipboardData, setClipboardData, malloc;
	static readonly Dictionary<string, byte[]> privateClipboardData = new( StringComparer.OrdinalIgnoreCase );

	bool ISdlStatic.HasClipboardData( string mimeType )
	{
		if ( string.IsNullOrEmpty( mimeType ) ) return false;
		if ( Hosting.Offscreen ) return privateClipboardData.ContainsKey( mimeType );
		using var mime = new Utf8( mimeType );
		return ((delegate* unmanaged< byte*, byte >)Api.Get( ref hasClipboardData, "SDL_HasClipboardData" ))( mime.Pointer ) != 0;
	}

	// SDL's memory, the caller's to Free
	IntPtr ISdlStatic.GetClipboardData( string mimeType, out ulong length )
	{
		length = 0;
		if ( string.IsNullOrEmpty( mimeType ) ) return 0;
		if ( Hosting.Offscreen )
		{
			if ( !privateClipboardData.TryGetValue( mimeType, out var kept ) ) return 0;
			var copy = ((delegate* unmanaged< nuint, nint >)Api.Get( ref malloc, "SDL_malloc" ))( (nuint)kept.Length );
			if ( copy == 0 ) return 0;
			kept.CopyTo( new Span<byte>( (void*)copy, kept.Length ) );
			length = (ulong)kept.Length;
			return copy;
		}

		using var mime = new Utf8( mimeType );
		nuint size = 0;
		var data = ((delegate* unmanaged< byte*, nuint*, nint >)Api.Get( ref getClipboardData, "SDL_GetClipboardData" ))( mime.Pointer, &size );
		length = data == 0 ? 0 : size;
		return data;
	}

	struct Offered
	{
		public nuint Size;
	}

	// SDL asks for the bytes when a program pastes them, and says when it has let go of them
	bool ISdlStatic.SetClipboardBytes( string mimeType, ReadOnlySpan<byte> data )
	{
		if ( string.IsNullOrEmpty( mimeType ) || data.IsEmpty ) return false;
		if ( Hosting.Offscreen )
		{
			privateClipboardData.Clear();
			privateClipboardData[mimeType] = data.ToArray();
			return true;
		}

		var offered = (Offered*)NativeMemory.Alloc( (nuint)sizeof( Offered ) + (nuint)data.Length );
		offered->Size = (nuint)data.Length;
		data.CopyTo( new Span<byte>( offered + 1, data.Length ) );
		using var mime = new Utf8( mimeType );
		var types = mime.Pointer;
		return ((delegate* unmanaged< delegate* unmanaged< void*, byte*, nuint*, void* >, delegate* unmanaged< void*, void >, void*, byte**, nuint, byte >)Api.Get( ref setClipboardData, "SDL_SetClipboardData" ))( &OfferClipboard, &ReleaseClipboard, offered, &types, 1 ) != 0;
	}

	[UnmanagedCallersOnly]
	static void* OfferClipboard( void* userdata, byte* mimeType, nuint* size )
	{
		var offered = (Offered*)userdata;
		*size = offered->Size;
		return offered + 1;
	}

	[UnmanagedCallersOnly]
	static void ReleaseClipboard( void* userdata ) => NativeMemory.Free( userdata );

	void ISdlStatic.DelayPrecise( ulong ns ) => ((delegate* unmanaged< ulong, void >)Api.Get( ref delayPrecise, "SDL_DelayPrecise" ))( ns );

	static void Cancel( IntPtr callback, IntPtr userdata )
	{
		TellOnce( "a file dialog was asked for off screen: answered as cancelled" );
		((delegate* unmanaged< nint, nint, int, void >)callback)( userdata, 0, -1 );
	}

	void ISdlStatic.ShowOpenFolderDialogAt( IntPtr callback, IntPtr userdata, IntPtr window, IntPtr defaultPath )
	{
		if ( Hosting.Offscreen ) Cancel( callback, userdata );
		else ((delegate* unmanaged< nint, nint, nint, nint, byte, void >)Api.Get( ref showOpenFolderDialog, "SDL_ShowOpenFolderDialog" ))( callback, userdata, window, defaultPath, 0 );
	}

	void ISdlStatic.ShowOpenFileDialog( IntPtr callback, IntPtr userdata, IntPtr window, IntPtr filters, int filterCount, IntPtr defaultPath, bool allowMany )
	{
		if ( Hosting.Offscreen ) Cancel( callback, userdata );
		else ((delegate* unmanaged< nint, nint, nint, nint, int, nint, byte, void >)Api.Get( ref showOpenFileDialog, "SDL_ShowOpenFileDialog" ))( callback, userdata, window, filters, filterCount, defaultPath, (byte)(allowMany ? 1 : 0) );
	}

	void ISdlStatic.ShowSaveFileDialog( IntPtr callback, IntPtr userdata, IntPtr window, IntPtr filters, int filterCount, IntPtr defaultPath )
	{
		if ( Hosting.Offscreen ) Cancel( callback, userdata );
		else ((delegate* unmanaged< nint, nint, nint, nint, int, nint, void >)Api.Get( ref showSaveFileDialog, "SDL_ShowSaveFileDialog" ))( callback, userdata, window, filters, filterCount, defaultPath );
	}

	nint Surface( nint window ) => ((delegate* unmanaged< nint, nint >)Api.Get( ref getWindowSurface, "SDL_GetWindowSurface" ))( window );

	bool Update( nint window ) => ((delegate* unmanaged< nint, byte >)Api.Get( ref updateWindowSurface, "SDL_UpdateWindowSurface" ))( window ) != 0;

	bool ISdlStatic.FillWindowColor( IntPtr window, byte red, byte green, byte blue, byte alpha )
	{
		var surface = Surface( window );
		if ( surface == 0 ) return false;
		var color = ((delegate* unmanaged< nint, byte, byte, byte, byte, uint >)Api.Get( ref mapSurfaceRgba, "SDL_MapSurfaceRGBA" ))( surface, red, green, blue, alpha );
		return ((delegate* unmanaged< nint, nint, uint, byte >)Api.Get( ref fillSurfaceRect, "SDL_FillSurfaceRect" ))( surface, 0, color ) != 0 && Update( window );
	}

	bool ISdlStatic.PresentWindowPixels( IntPtr window, int width, int height, IntPtr pixels, int pitch )
	{
		var target = Surface( window );
		if ( target == 0 ) return false;
		var source = ((delegate* unmanaged< int, int, uint, nint, int, nint >)Api.Get( ref createSurfaceFrom, "SDL_CreateSurfaceFrom" ))( width, height, PixelFormatRgba32, pixels, pitch );
		if ( source == 0 ) return false;
		try
		{
			return ((delegate* unmanaged< nint, nint, nint, nint, byte >)Api.Get( ref blitSurface, "SDL_BlitSurface" ))( source, 0, target, 0 ) != 0 && Update( window );
		}
		finally
		{
			((delegate* unmanaged< nint, void >)Api.Get( ref destroySurface, "SDL_DestroySurface" ))( source );
		}
	}

	// Stacking without focus (the overlay panels): Win32, as SDL has no call for either

	[DllImport( "user32.dll" )]
	static extern bool SetWindowPos( nint hwnd, nint after, int x, int y, int cx, int cy, uint flags );

	const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10, NoOwnerZOrder = 0x200;

	internal static nint Hwnd( nint window )
	{
		if ( !OperatingSystem.IsWindows() || window == 0 ) return 0;
		var props = ((delegate* unmanaged< nint, uint >)Api.Get( ref getWindowProperties, "SDL_GetWindowProperties" ))( window );
		using var key = new Utf8( "SDL.window.win32.hwnd" );
		return ((delegate* unmanaged< uint, byte*, nint, nint >)Api.Get( ref getPointerProperty, "SDL_GetPointerProperty" ))( props, key.Pointer, 0 );
	}

	void ISdlStatic.SendWindowToBack( IntPtr window )
	{
		if ( Hwnd( window ) is var hwnd and not 0 ) SetWindowPos( hwnd, 1, 0, 0, 0, 0, NoSize | NoMove | NoActivate | NoOwnerZOrder );
	}

	void ISdlStatic.RaiseWindowWithoutFocus( IntPtr window )
	{
		if ( !Hosting.Offscreen && Hwnd( window ) is var hwnd and not 0 ) SetWindowPos( hwnd, 0, 0, 0, 0, 0, NoSize | NoMove | NoActivate | NoOwnerZOrder );
	}

	bool ISdlStatic.SetWindowExternalDropTarget( IntPtr window, IntPtr callbacks )
	{
		TellOnce( "dropping files from outside onto a window isn't supported" );
		return false;
	}

	int ISdlStatic.BeginExternalDrag( IntPtr window, string files, string text )
	{
		TellOnce( "dragging out of a window isn't supported" );
		return 0;
	}

	void ISdlStatic.SetWindowMouseTransparent( IntPtr window, bool transparent ) => TellOnce( "click-through windows aren't supported" );
	void ISdlStatic.SetWindowCanMaximize( IntPtr window, bool canMaximize ) => TellOnce( "a window's maximise button can't be turned off" );
	void ISdlStatic.SetWindowHasShadow( IntPtr window, bool hasShadow ) => TellOnce( "a window's shadow can't be changed" );
	void ISdlStatic.SetWindowRoundedCorners( IntPtr window, bool rounded ) => TellOnce( "a window's corners can't be changed" );
	void ISdlStatic.SetWindowInTaskbar( IntPtr window, bool inTaskbar ) => TellOnce( "a window can't be left out of the taskbar" );
	void ISdlStatic.SetWindowCanClose( IntPtr window, bool canClose ) => TellOnce( "a window's close button can't be turned off" );
	void ISdlStatic.SetWindowTaskbarOverlayIcon( IntPtr window, int width, int height, IntPtr pixels, string description ) => TellOnce( "taskbar overlay icons aren't supported" );
}

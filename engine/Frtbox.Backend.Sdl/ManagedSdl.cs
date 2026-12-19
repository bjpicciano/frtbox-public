using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;
using Calls = Borealis.Sdl.SdlApi.Calls;
using Flags = NativeEngine.Sdl.WindowFlags;

namespace Frtbox.Backend.Sdl;

// The engine calls SDL through Borealis.Sdl's table (SdlApi.Calls) and Facepunch's sdl_support library (SdlApi.Extensions), not the generated binding: the calls this backend makes its own way (off screen hosting, the windows it captures, the private clipboard, the dialogs it cancels) are pointed at it, and so are sdl_support's, which isn't here
internal static unsafe class ManagedSdl
{
	static readonly ISdlStatic sdl = new SdlProvider();
	static nint malloc;

	internal static void Install()
	{
		// The table loads SDL3 when first touched, and can't again if it isn't found then: it is told ours first, and left alone where there is none (a dedicated server's export)
		try { _ = Api.Library; }
		catch ( DllNotFoundException ) { return; }

		Borealis.Sdl.SdlApi.ExtensionOverride = Extension;

		Calls.CreateWindow = &CreateWindow;
		Calls.CreateWindowWithProperties = &CreateWindowWithProperties;
		Calls.CreatePopupWindow = &CreatePopupWindow;
		Calls.DestroyWindow = &DestroyWindow;
		Calls.DestroyWindowSurface = &DestroyWindowSurface;
		Calls.RaiseWindow = &RaiseWindow;
		Calls.SetWindowPosition = &SetWindowPosition;
		Calls.SetWindowFullscreen = &SetWindowFullscreen;
		Calls.MaximizeWindow = &MaximizeWindow;
		Calls.CaptureMouse = &CaptureMouse;
		Calls.WarpMouseInWindow = &WarpMouseInWindow;
		Calls.SetWindowRelativeMouseMode = &SetWindowRelativeMouseMode;
		Calls.GetWindowRelativeMouseMode = &GetWindowRelativeMouseMode;
		Calls.SetClipboardText = &SetClipboardText;
		Calls.GetClipboardText = &GetClipboardText;
		Calls.HasClipboardText = &HasClipboardText;
		Calls.HasClipboardData = &HasClipboardData;
		Calls.GetClipboardData = &GetClipboardData;
		Calls.ShowOpenFileDialog = &ShowOpenFileDialog;
		Calls.ShowSaveFileDialog = &ShowSaveFileDialog;
	}

	static nint Extension( string name ) => name switch
	{
		"SDL_SetClipboardBytes" => (nint)(delegate* unmanaged< byte*, byte*, int, byte >)&SetClipboardBytes,
		"SDL_CreateStartupWindow" => (nint)(delegate* unmanaged< byte*, int, int, ulong, nint >)&CreateStartupWindow,
		"SDL_FillWindowColor" => (nint)(delegate* unmanaged< nint, byte, byte, byte, byte, byte >)&FillWindowColor,
		"SDL_PresentWindowPixels" => (nint)(delegate* unmanaged< nint, int, int, nint, int, byte >)&PresentWindowPixels,
		"SDL_ShowOpenFolderDialogAt" => (nint)(delegate* unmanaged< nint, nint, nint, nint, void >)&ShowOpenFolderDialogAt,
		"SDL_GetPathDriveType" => (nint)(delegate* unmanaged< byte*, byte* >)&GetPathDriveType,
		"SDL_SetWindowExternalDropTarget" => (nint)(delegate* unmanaged< nint, nint, byte >)&SetWindowExternalDropTarget,
		"SDL_BeginExternalDrag" => (nint)(delegate* unmanaged< nint, byte*, byte*, int >)&BeginExternalDrag,
		"SDL_SetWindowMouseTransparent" => (nint)(delegate* unmanaged< nint, byte, void >)&SetWindowMouseTransparent,
		"SDL_SetWindowCanMaximize" => (nint)(delegate* unmanaged< nint, byte, void >)&SetWindowCanMaximize,
		"SDL_SetWindowHasShadow" => (nint)(delegate* unmanaged< nint, byte, void >)&SetWindowHasShadow,
		"SDL_SetWindowRoundedCorners" => (nint)(delegate* unmanaged< nint, byte, void >)&SetWindowRoundedCorners,
		"SDL_SendWindowToBack" => (nint)(delegate* unmanaged< nint, void >)&SendWindowToBack,
		"SDL_RaiseWindowWithoutFocus" => (nint)(delegate* unmanaged< nint, void >)&RaiseWindowWithoutFocus,
		"SDL_SetWindowInTaskbar" => (nint)(delegate* unmanaged< nint, byte, void >)&SetWindowInTaskbar,
		"SDL_SetWindowCanClose" => (nint)(delegate* unmanaged< nint, byte, void >)&SetWindowCanClose,
		"SDL_SetWindowTaskbarOverlayIcon" => (nint)(delegate* unmanaged< nint, int, int, nint, byte*, void >)&SetWindowTaskbarOverlayIcon,
		_ => 0,
	};

	static byte B( bool value ) => (byte)(value ? 1 : 0);

	[UnmanagedCallersOnly] static nint CreateWindow( byte* title, int width, int height, ulong flags ) => sdl.CreateWindow( Utf8.From( title ), width, height, (Flags)flags );
	[UnmanagedCallersOnly] static nint CreateWindowWithProperties( uint props ) => sdl.CreateWindowWithProperties( props );
	[UnmanagedCallersOnly] static nint CreatePopupWindow( nint parent, int x, int y, int width, int height, ulong flags ) => sdl.CreatePopupWindow( parent, x, y, width, height, (Flags)flags );
	[UnmanagedCallersOnly] static void DestroyWindow( nint window ) => sdl.DestroyWindow( window );
	[UnmanagedCallersOnly] static byte DestroyWindowSurface( nint window ) => B( sdl.DestroyWindowSurface( window ) );
	[UnmanagedCallersOnly] static byte RaiseWindow( nint window ) => B( sdl.RaiseWindow( window ) );
	[UnmanagedCallersOnly] static byte SetWindowPosition( nint window, int x, int y ) => B( sdl.SetWindowPosition( window, x, y ) );
	[UnmanagedCallersOnly] static byte SetWindowFullscreen( nint window, byte fullscreen ) => B( sdl.SetWindowFullscreen( window, fullscreen != 0 ) );
	[UnmanagedCallersOnly] static byte MaximizeWindow( nint window ) => B( sdl.MaximizeWindow( window ) );
	[UnmanagedCallersOnly] static byte CaptureMouse( byte capture ) => B( sdl.CaptureMouse( capture != 0 ) );
	[UnmanagedCallersOnly] static void WarpMouseInWindow( nint window, float x, float y ) => sdl.WarpMouseInWindow( window, x, y );
	[UnmanagedCallersOnly] static byte SetWindowRelativeMouseMode( nint window, byte relative ) => B( sdl.SetWindowRelativeMouseMode( window, relative != 0 ) );
	[UnmanagedCallersOnly] static byte GetWindowRelativeMouseMode( nint window ) => B( sdl.GetWindowRelativeMouseMode( window ) );
	[UnmanagedCallersOnly] static byte SetClipboardText( byte* text ) => B( sdl.SetClipboardText( Utf8.From( text ) ) );
	[UnmanagedCallersOnly] static byte HasClipboardText() => B( sdl.HasClipboardText() );
	[UnmanagedCallersOnly] static byte HasClipboardData( byte* mimeType ) => B( sdl.HasClipboardData( Utf8.From( mimeType ) ) );
	[UnmanagedCallersOnly] static nint GetClipboardData( byte* mimeType, ulong* length ) => sdl.GetClipboardData( Utf8.From( mimeType ), out *length );
	[UnmanagedCallersOnly] static void ShowOpenFileDialog( nint callback, nint userdata, nint window, nint filters, int count, nint defaultPath, byte allowMany ) => sdl.ShowOpenFileDialog( callback, userdata, window, filters, count, defaultPath, allowMany != 0 );
	[UnmanagedCallersOnly] static void ShowSaveFileDialog( nint callback, nint userdata, nint window, nint filters, int count, nint defaultPath ) => sdl.ShowSaveFileDialog( callback, userdata, window, filters, count, defaultPath );

	// Its caller frees it with SDL_free, as SDL's own
	[UnmanagedCallersOnly]
	static byte* GetClipboardText()
	{
		var bytes = System.Text.Encoding.UTF8.GetBytes( sdl.GetClipboardText() ?? "" );
		var copy = (byte*)((delegate* unmanaged< nuint, nint >)Api.Get( ref malloc, "SDL_malloc" ))( (nuint)bytes.Length + 1 );
		if ( copy is null ) return null;
		bytes.CopyTo( new Span<byte>( copy, bytes.Length ) );
		copy[bytes.Length] = 0;
		return copy;
	}

	[UnmanagedCallersOnly] static byte SetClipboardBytes( byte* mimeType, byte* data, int length ) => B( sdl.SetClipboardBytes( Utf8.From( mimeType ), new ReadOnlySpan<byte>( data, length ) ) );
	[UnmanagedCallersOnly] static nint CreateStartupWindow( byte* title, int width, int height, ulong flags ) => sdl.CreateStartupWindow( Utf8.From( title ), width, height, (Flags)flags );
	[UnmanagedCallersOnly] static byte FillWindowColor( nint window, byte red, byte green, byte blue, byte alpha ) => B( sdl.FillWindowColor( window, red, green, blue, alpha ) );
	[UnmanagedCallersOnly] static byte PresentWindowPixels( nint window, int width, int height, nint pixels, int pitch ) => B( sdl.PresentWindowPixels( window, width, height, pixels, pitch ) );
	[UnmanagedCallersOnly] static void ShowOpenFolderDialogAt( nint callback, nint userdata, nint window, nint defaultPath ) => sdl.ShowOpenFolderDialogAt( callback, userdata, window, defaultPath );
	// No drive types are told apart: an empty answer, as for a path sdl_support can't place
	[UnmanagedCallersOnly] static byte* GetPathDriveType( byte* path ) => null;
	[UnmanagedCallersOnly] static byte SetWindowExternalDropTarget( nint window, nint callbacks ) => B( sdl.SetWindowExternalDropTarget( window, callbacks ) );
	[UnmanagedCallersOnly] static int BeginExternalDrag( nint window, byte* files, byte* text ) => sdl.BeginExternalDrag( window, Utf8.From( files ), Utf8.From( text ) );
	[UnmanagedCallersOnly] static void SetWindowMouseTransparent( nint window, byte transparent ) => sdl.SetWindowMouseTransparent( window, transparent != 0 );
	[UnmanagedCallersOnly] static void SetWindowCanMaximize( nint window, byte canMaximize ) => sdl.SetWindowCanMaximize( window, canMaximize != 0 );
	[UnmanagedCallersOnly] static void SetWindowHasShadow( nint window, byte hasShadow ) => sdl.SetWindowHasShadow( window, hasShadow != 0 );
	[UnmanagedCallersOnly] static void SetWindowRoundedCorners( nint window, byte rounded ) => sdl.SetWindowRoundedCorners( window, rounded != 0 );
	[UnmanagedCallersOnly] static void SendWindowToBack( nint window ) => sdl.SendWindowToBack( window );
	[UnmanagedCallersOnly] static void RaiseWindowWithoutFocus( nint window ) => sdl.RaiseWindowWithoutFocus( window );
	[UnmanagedCallersOnly] static void SetWindowInTaskbar( nint window, byte inTaskbar ) => sdl.SetWindowInTaskbar( window, inTaskbar != 0 );
	[UnmanagedCallersOnly] static void SetWindowCanClose( nint window, byte canClose ) => sdl.SetWindowCanClose( window, canClose != 0 );
	[UnmanagedCallersOnly] static void SetWindowTaskbarOverlayIcon( nint window, int width, int height, nint pixels, byte* description ) => sdl.SetWindowTaskbarOverlayIcon( window, width, height, pixels, Utf8.From( description ) );
}

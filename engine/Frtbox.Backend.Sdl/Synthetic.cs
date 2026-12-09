using Native = NativeEngine.Sdl;

namespace Frtbox.Backend.Sdl;

// An off-screen window never has the desktop's focus and the engine drops input without it, so Begin has SDL's focus queries answer with the game window; the desktop's focus is never touched
public static unsafe class Synthetic
{
	internal static bool Focused { get; private set; }

	public static bool Begin()
	{
		if ( !Hosting.Offscreen || GameWindowGlue.Current == IntPtr.Zero ) return false;
		Focused = true;
		Push( new Native.Event { Motion = new Native.MouseMotionEvent { Common = Common( Native.EventType.WindowFocusGained ), WindowID = WindowId() } } );
		return true;
	}

	public static void End()
	{
		if ( !Focused ) return;
		Focused = false;
		Push( new Native.Event { Motion = new Native.MouseMotionEvent { Common = Common( Native.EventType.WindowFocusLost ), WindowID = WindowId() } } );
	}

	// By USB scancode as SDL numbers them (SDL_SCANCODE_W is 26, space 44)
	public static void Key( int scancode, bool down )
	{
		if ( !Focused ) return;
		var type = down ? Native.EventType.KeyDown : Native.EventType.KeyUp;
		Push( new Native.Event { Key = new Native.KeyboardEvent { Common = Common( type ), WindowID = WindowId(), Scancode = scancode, Key = KeyFor( scancode ), Down = (byte)(down ? 1 : 0) } } );
	}

	public static void MouseMove( float x, float y )
	{
		if ( !Focused ) return;
		var (dx, dy) = (x - lastX, y - lastY);
		(lastX, lastY) = (x, y);
		Push( new Native.Event { Motion = new Native.MouseMotionEvent { Common = Common( Native.EventType.MouseMotion ), WindowID = WindowId(), X = x, Y = y, XRel = dx, YRel = dy } } );
	}

	// Buttons as SDL numbers them: 1 left, 2 middle, 3 right
	public static void MouseButton( int button, bool down, float x, float y )
	{
		if ( !Focused ) return;
		(lastX, lastY) = (x, y);
		var type = down ? Native.EventType.MouseButtonDown : Native.EventType.MouseButtonUp;
		Push( new Native.Event { Button = new Native.MouseButtonEvent { Common = Common( type ), WindowID = WindowId(), Button = (byte)button, Down = (byte)(down ? 1 : 0), Clicks = 1, X = x, Y = y } } );
	}

	public static void Wheel( int notches )
	{
		if ( !Focused ) return;
		Push( new Native.Event { Wheel = new Native.MouseWheelEvent { Common = Common( Native.EventType.MouseWheel ), WindowID = WindowId(), Y = notches, IntegerY = notches, MouseX = lastX, MouseY = lastY } } );
	}

	static float lastX, lastY;

	static Native.CommonEvent Common( Native.EventType type ) => new() { Type = type, Timestamp = (ulong)Environment.TickCount64 * 1_000_000 };

	static nint getWindowId, getKeyFromScancode, pushEvent;

	static uint WindowId() => ((delegate* unmanaged< nint, uint >)Api.Get( ref getWindowId, "SDL_GetWindowID" ))( GameWindowGlue.Current );

	static uint KeyFor( int scancode ) => ((delegate* unmanaged< int, uint, byte, uint >)Api.Get( ref getKeyFromScancode, "SDL_GetKeyFromScancode" ))( scancode, 0, 1 );

	static void Push( Native.Event e ) => ((delegate* unmanaged< Native.Event*, byte >)Api.Get( ref pushEvent, "SDL_PushEvent" ))( &e );
}

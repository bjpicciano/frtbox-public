using System;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Tools.Framework;

// Reached by reflection from the editor's MCP scripts. Only in automation: never input into a session someone is using.
internal static unsafe class AutomationInput
{
	// QEvent::Type
	public const int MouseButtonPress = 2, MouseButtonRelease = 3, MouseButtonDblClick = 4, MouseMove = 5, KeyPress = 6, KeyRelease = 7;

	static delegate* unmanaged< IntPtr, int, double, double, int, int, int, int > mouse;
	static delegate* unmanaged< IntPtr, double, double, int, int, int > wheel;
	static delegate* unmanaged< IntPtr, int, int, int, char*, int > key;

	internal static void Install( IntPtr glue )
	{
		if ( !ToolFramework.Automation ) return;
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_test_input_mouse", out var m ) ) mouse = (delegate* unmanaged< IntPtr, int, double, double, int, int, int, int >)m;
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_test_input_wheel", out var w ) ) wheel = (delegate* unmanaged< IntPtr, double, double, int, int, int >)w;
		if ( NativeLibrary.TryGetExport( glue, "frtbox_qtglue_test_input_key", out var k ) ) key = (delegate* unmanaged< IntPtr, int, int, int, char*, int >)k;
	}

	// Qt::MouseButton and Qt::KeyboardModifiers values.
	public static bool Mouse( IntPtr widget, int type, float x, float y, int button, int buttons, int modifiers )
		=> mouse is not null && widget != IntPtr.Zero && mouse( widget, type, x, y, button, buttons, modifiers ) != 0;

	// Eighths of a degree (120 a notch).
	public static bool Wheel( IntPtr widget, float x, float y, int angleDelta, int modifiers )
		=> wheel is not null && widget != IntPtr.Zero && wheel( widget, x, y, angleDelta, modifiers ) != 0;

	// A Qt::Key.
	public static bool Key( IntPtr widget, bool press, int qtKey, int modifiers, string text = null )
	{
		if ( key is null || widget == IntPtr.Zero ) return false;
		fixed ( char* t = text ) return key( widget, press ? KeyPress : KeyRelease, qtKey, modifiers, t ) != 0;
	}
}

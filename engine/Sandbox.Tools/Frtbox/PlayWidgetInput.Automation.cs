using System;

namespace Editor;

internal sealed partial class PlayWidgetInput
{
	// Qt's offscreen platform (automation mode): no native or SDL window and no OS cursor, so capture is the automation cursor's motion.
	sealed class Automation : Platform
	{
		internal static bool Applies => WidgetWindows.Painter is not null;

		Vector2 last;

		internal override bool BeginCapture( SceneRenderingWidget widget )
		{
			last = Application.UnscaledCursorPosition;
			return true;
		}

		internal override void EndCapture( SceneRenderingWidget widget ) { }

		internal override Vector2 TakeMotion()
		{
			var now = Application.UnscaledCursorPosition;
			var motion = now - last;
			last = now;
			return motion;
		}

		internal override void WarpCursor( Vector2 screenPosition )
		{
			Application.CursorPosition = screenPosition;
			last = Application.UnscaledCursorPosition;
		}

		internal override int ScanCode( KeyEvent e ) => ScanCodeOf( e.Key );

		internal override Vector2 WheelAngle( WheelEvent e ) => e.AngleDelta;

		// The offscreen platform sends the pointer's events to the widget that was pressed anyway
		internal override void GrabMouse( IntPtr qWidget ) { }

		internal override void ReleaseMouse( IntPtr qWidget ) { }

		// SDL's scancodes, as a US keyboard lays them out
		internal static int ScanCodeOf( KeyCode key )
		{
			var k = (int)key;
			if ( k >= (int)KeyCode.A && k <= (int)KeyCode.Z ) return 4 + (k - (int)KeyCode.A);
			if ( k >= (int)KeyCode.Num1 && k <= (int)KeyCode.Num9 ) return 30 + (k - (int)KeyCode.Num1);
			if ( k >= (int)KeyCode.F1 && k <= (int)KeyCode.F12 ) return 58 + (k - (int)KeyCode.F1);
			return key switch
			{
				KeyCode.Num0 => 39,
				KeyCode.Return or KeyCode.Enter => 40,
				KeyCode.Escape => 41,
				KeyCode.Backspace => 42,
				KeyCode.Tab => 43,
				KeyCode.Space => 44,
				KeyCode.Right => 79,
				KeyCode.Left => 80,
				KeyCode.Down => 81,
				KeyCode.Up => 82,
				KeyCode.Control => 224,
				KeyCode.Shift => 225,
				KeyCode.Alt => 226,
				_ => 0,
			};
		}
	}
}

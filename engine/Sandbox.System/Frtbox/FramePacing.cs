namespace Frtbox;

// From the editor's Qt glue: a mouse button ends the wait for the next frame, so however low fps_max a click's press and release reach the editor in frames of their own. Null outside the editor.
public static class FramePacing
{
	public static Func<bool> InputPending { get; set; }
}

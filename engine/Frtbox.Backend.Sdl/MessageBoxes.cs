namespace Frtbox.Backend.Sdl;

// SDL3's simple message box needs no window and no SDL_Init, so it works before Qt is up
internal static unsafe class MessageBoxes
{
	// SDL_MESSAGEBOX_ERROR
	const uint Error = 0x10;

	static nint showSimple, getError;

	public static void Show( string title, string message )
	{
		using var t = new Utf8( title );
		using var m = new Utf8( message );
		var shown = ((delegate* unmanaged< uint, byte*, byte*, nint, byte >)Api.Get( ref showSimple, "SDL_ShowSimpleMessageBox" ))( Error, t.Pointer, m.Pointer, 0 ) != 0;
		if ( !shown ) throw new InvalidOperationException( Utf8.From( ((delegate* unmanaged< byte* >)Api.Get( ref getError, "SDL_GetError" ))() ) );
	}
}

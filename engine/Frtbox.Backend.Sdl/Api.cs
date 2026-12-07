using System.Runtime.InteropServices;
using System.Text;

namespace Frtbox.Backend.Sdl;

internal static unsafe class Api
{
	static nint library;

	public static string LoadedFrom => Frtbox.Audio.Native.Sdl3Library.LoadedFrom;

	public static nint Library
	{
		get
		{
			if ( library != 0 ) return library;
			var handle = Frtbox.Audio.Native.Sdl3Library.Load();
			// Borealis.Sdl wraps the engine's windows: it must use this same SDL3
			if ( Path.IsPathRooted( LoadedFrom ) ) Borealis.Sdl.SdlLibrary.Path = LoadedFrom;
			return library = handle;
		}
	}

	public static nint Get( ref nint slot, string name )
	{
		if ( slot != 0 ) return slot;
		if ( !NativeLibrary.TryGetExport( Library, name, out var export ) ) throw new EntryPointNotFoundException( $"SDL3 ({LoadedFrom}) has no {name}" );
		return slot = export;
	}

	public static bool Has( string name ) => NativeLibrary.TryGetExport( Library, name, out _ );
}

internal readonly unsafe ref struct Utf8
{
	readonly nint memory;

	public Utf8( string text ) => memory = text is null ? 0 : Marshal.StringToCoTaskMemUTF8( text );

	public byte* Pointer => (byte*)memory;

	public void Dispose()
	{
		if ( memory != 0 ) Marshal.FreeCoTaskMem( memory );
	}

	public static string From( byte* text ) => text is null ? null : Encoding.UTF8.GetString( MemoryMarshal.CreateReadOnlySpanFromNullTerminated( text ) );
}

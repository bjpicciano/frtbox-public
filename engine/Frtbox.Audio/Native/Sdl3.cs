using System.Runtime.InteropServices;

namespace Frtbox.Audio.Native;

// Called through function pointers, not an import resolver: the engine sets its own on every assembly, and the game
// window's SDL3 is this same one. SDL3's bool is one byte.
internal static unsafe class Sdl3
{
	internal const uint InitAudio = 0x00000010;
	internal const uint DefaultPlaybackDevice = 0xFFFFFFFF;
	internal const uint DefaultRecordingDevice = 0xFFFFFFFE;

	internal const int AudioS16 = 0x8010;
	internal const int AudioF32 = 0x8120;

	internal const string HintAudioDriver = "SDL_AUDIO_DRIVER";

	[StructLayout( LayoutKind.Sequential )]
	internal struct AudioSpec
	{
		public int Format;
		public int Channels;
		public int Freq;
	}

	static nint Get( ref nint slot, string name )
	{
		if ( slot != 0 ) return slot;
		if ( !NativeLibrary.TryGetExport( Sdl3Library.Load(), name, out var export ) )
			throw new EntryPointNotFoundException( $"SDL3 ({Sdl3Library.LoadedFrom}) has no {name}" );
		return slot = export;
	}

	static nint getVersion, initSubSystem, quitSubSystem, wasInit, getError, free, setHint, getCurrentAudioDriver, getAudioPlaybackDevices,
		getAudioRecordingDevices, getAudioDeviceName, getAudioDeviceFormat, openAudioDeviceStream, setAudioStreamGetCallback, getAudioStreamDevice,
		resumeAudioStreamDevice, pauseAudioStreamDevice, audioStreamDevicePaused, putAudioStreamData, getAudioStreamData, getAudioStreamAvailable,
		getAudioStreamQueued, clearAudioStream, setAudioStreamGain, destroyAudioStream;

	internal static int GetVersion() => ((delegate* unmanaged[Cdecl]< int >)Get( ref getVersion, "SDL_GetVersion" ))();

	internal static bool InitSubSystem( uint flags ) => ((delegate* unmanaged[Cdecl]< uint, byte >)Get( ref initSubSystem, "SDL_InitSubSystem" ))( flags ) != 0;

	internal static void QuitSubSystem( uint flags ) => ((delegate* unmanaged[Cdecl]< uint, void >)Get( ref quitSubSystem, "SDL_QuitSubSystem" ))( flags );

	internal static uint WasInit( uint flags ) => ((delegate* unmanaged[Cdecl]< uint, uint >)Get( ref wasInit, "SDL_WasInit" ))( flags );

	internal static IntPtr GetErrorPtr() => ((delegate* unmanaged[Cdecl]< IntPtr >)Get( ref getError, "SDL_GetError" ))();

	internal static void Free( void* mem ) => ((delegate* unmanaged[Cdecl]< void*, void >)Get( ref free, "SDL_free" ))( mem );

	internal static bool SetHint( string name, string? value )
	{
		var n = Marshal.StringToCoTaskMemUTF8( name );
		var v = value is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8( value );
		try
		{
			return ((delegate* unmanaged[Cdecl]< IntPtr, IntPtr, byte >)Get( ref setHint, "SDL_SetHint" ))( n, v ) != 0;
		}
		finally
		{
			Marshal.FreeCoTaskMem( n );
			Marshal.FreeCoTaskMem( v );
		}
	}

	internal static IntPtr GetCurrentAudioDriverPtr() => ((delegate* unmanaged[Cdecl]< IntPtr >)Get( ref getCurrentAudioDriver, "SDL_GetCurrentAudioDriver" ))();

	internal static uint* GetAudioPlaybackDevices( out int count )
	{
		int n;
		var list = ((delegate* unmanaged[Cdecl]< int*, uint* >)Get( ref getAudioPlaybackDevices, "SDL_GetAudioPlaybackDevices" ))( &n );
		count = n;
		return list;
	}

	internal static uint* GetAudioRecordingDevices( out int count )
	{
		int n;
		var list = ((delegate* unmanaged[Cdecl]< int*, uint* >)Get( ref getAudioRecordingDevices, "SDL_GetAudioRecordingDevices" ))( &n );
		count = n;
		return list;
	}

	internal static IntPtr GetAudioDeviceNamePtr( uint device ) => ((delegate* unmanaged[Cdecl]< uint, IntPtr >)Get( ref getAudioDeviceName, "SDL_GetAudioDeviceName" ))( device );

	internal static bool GetAudioDeviceFormat( uint device, out AudioSpec spec, out int sampleFrames )
	{
		AudioSpec s;
		int frames;
		var ok = ((delegate* unmanaged[Cdecl]< uint, AudioSpec*, int*, byte >)Get( ref getAudioDeviceFormat, "SDL_GetAudioDeviceFormat" ))( device, &s, &frames ) != 0;
		spec = s;
		sampleFrames = frames;
		return ok;
	}

	internal static IntPtr OpenAudioDeviceStream( uint device, in AudioSpec spec, delegate* unmanaged[Cdecl]< IntPtr, IntPtr, int, int, void > callback, IntPtr userdata )
	{
		fixed ( AudioSpec* s = &spec )
			return ((delegate* unmanaged[Cdecl]< uint, AudioSpec*, delegate* unmanaged[Cdecl]< IntPtr, IntPtr, int, int, void >, IntPtr, IntPtr >)Get( ref openAudioDeviceStream, "SDL_OpenAudioDeviceStream" ))( device, s, callback, userdata );
	}

	internal static bool SetAudioStreamGetCallback( IntPtr stream, delegate* unmanaged[Cdecl]< IntPtr, IntPtr, int, int, void > callback, IntPtr userdata )
		=> ((delegate* unmanaged[Cdecl]< IntPtr, delegate* unmanaged[Cdecl]< IntPtr, IntPtr, int, int, void >, IntPtr, byte >)Get( ref setAudioStreamGetCallback, "SDL_SetAudioStreamGetCallback" ))( stream, callback, userdata ) != 0;

	internal static uint GetAudioStreamDevice( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, uint >)Get( ref getAudioStreamDevice, "SDL_GetAudioStreamDevice" ))( stream );

	internal static bool ResumeAudioStreamDevice( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, byte >)Get( ref resumeAudioStreamDevice, "SDL_ResumeAudioStreamDevice" ))( stream ) != 0;

	internal static bool PauseAudioStreamDevice( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, byte >)Get( ref pauseAudioStreamDevice, "SDL_PauseAudioStreamDevice" ))( stream ) != 0;

	internal static bool AudioStreamDevicePaused( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, byte >)Get( ref audioStreamDevicePaused, "SDL_AudioStreamDevicePaused" ))( stream ) != 0;

	internal static bool PutAudioStreamData( IntPtr stream, void* buf, int len ) => ((delegate* unmanaged[Cdecl]< IntPtr, void*, int, byte >)Get( ref putAudioStreamData, "SDL_PutAudioStreamData" ))( stream, buf, len ) != 0;

	internal static int GetAudioStreamData( IntPtr stream, void* buf, int len ) => ((delegate* unmanaged[Cdecl]< IntPtr, void*, int, int >)Get( ref getAudioStreamData, "SDL_GetAudioStreamData" ))( stream, buf, len );

	internal static int GetAudioStreamAvailable( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, int >)Get( ref getAudioStreamAvailable, "SDL_GetAudioStreamAvailable" ))( stream );

	internal static int GetAudioStreamQueued( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, int >)Get( ref getAudioStreamQueued, "SDL_GetAudioStreamQueued" ))( stream );

	internal static bool ClearAudioStream( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, byte >)Get( ref clearAudioStream, "SDL_ClearAudioStream" ))( stream ) != 0;

	internal static bool SetAudioStreamGain( IntPtr stream, float gain ) => ((delegate* unmanaged[Cdecl]< IntPtr, float, byte >)Get( ref setAudioStreamGain, "SDL_SetAudioStreamGain" ))( stream, gain ) != 0;

	internal static void DestroyAudioStream( IntPtr stream ) => ((delegate* unmanaged[Cdecl]< IntPtr, void >)Get( ref destroyAudioStream, "SDL_DestroyAudioStream" ))( stream );

	internal static string GetError() => Marshal.PtrToStringUTF8( GetErrorPtr() ) ?? "";

	internal static string? GetCurrentAudioDriver() => Marshal.PtrToStringUTF8( GetCurrentAudioDriverPtr() );

	internal static string GetAudioDeviceName( uint device ) => Marshal.PtrToStringUTF8( GetAudioDeviceNamePtr( device ) ) ?? "";

	internal static uint[] GetDevices( bool recording )
	{
		var list = recording ? GetAudioRecordingDevices( out var count ) : GetAudioPlaybackDevices( out count );
		if ( list == null ) return [];
		try
		{
			return new ReadOnlySpan<uint>( list, count ).ToArray();
		}
		finally
		{
			Free( list );
		}
	}
}

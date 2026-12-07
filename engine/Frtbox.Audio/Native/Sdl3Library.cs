using System.Reflection;
using System.Runtime.InteropServices;

namespace Frtbox.Audio.Native;

// Nothing is loaded until first asked for, so a headless server without SDL3 never touches it.
public static class Sdl3Library
{
	static readonly Lock _lock = new();
	static int _audioRefs;
	static bool _hintSet;
	static bool? _available;
	static string? _loadedFrom;

	public static string PinnedVersion { get; } = ReadPinnedVersion();

	public static string? LoadedFrom => _loadedFrom;

	static IntPtr _handle;

	// The game window (Frtbox.Backend.Sdl) and audio both take SDL3 from here, so the process has one.
	public static IntPtr Load()
	{
		if ( _handle != IntPtr.Zero ) return _handle;
		lock ( _lock )
		{
			if ( _handle != IntPtr.Zero ) return _handle;
			foreach ( var candidate in Candidates() )
			{
				if ( !NativeLibrary.TryLoad( candidate, out var handle ) ) continue;
				_loadedFrom = candidate;
				return _handle = handle;
			}

			throw new DllNotFoundException( $"SDL3 isn't in {string.Join( ", ", Candidates() )}: {Missing}" );
		}
	}

	public const string Missing = "build (SboxBuild build stages it into game/bin/<platform>: python engine/Tools/NativeDeps/nativedeps.py fetch sdl3 --stage <it>) or set FRTBOX_SDL3";

	static string FileName => OperatingSystem.IsWindows() ? "SDL3.dll" : OperatingSystem.IsMacOS() ? "libSDL3.0.dylib" : "libSDL3.so.0";

	static IEnumerable<string> Candidates()
	{
		var env = Environment.GetEnvironmentVariable( "FRTBOX_SDL3" );
		if ( !string.IsNullOrEmpty( env ) ) yield return env;

		var beside = Path.Combine( AppContext.BaseDirectory, FileName );
		if ( File.Exists( beside ) ) yield return beside;

		if ( NativeFolderPath is { } staged ) yield return staged;

		yield return FileName;
		if ( !OperatingSystem.IsWindows() ) yield return OperatingSystem.IsMacOS() ? "libSDL3.dylib" : "libSDL3.so";
	}

	// A load by name finds the native folder only on Windows, where the launcher puts it on the search path; tests and tools
	// run from their own folders.
	public static string? NativeFolderPath
	{
		get
		{
			var platform = OperatingSystem.IsWindows() ? "win64" : OperatingSystem.IsMacOS() ? "osxarm64" : "linuxsteamrt64";
			for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
			{
				foreach ( var candidate in new[] { Path.Combine( dir.FullName, "bin", platform, FileName ), Path.Combine( dir.FullName, "game", "bin", platform, FileName ) } )
					if ( File.Exists( candidate ) ) return candidate;
			}
			return null;
		}
	}

	public static bool IsAvailable
	{
		get
		{
			lock ( _lock )
			{
				if ( _available is { } known ) return known;
				try
				{
					_available = Sdl3.GetVersion() >= 3_002_000;
				}
				catch ( Exception e ) when ( e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException )
				{
					_available = false;
				}
				return _available.Value;
			}
		}
	}

	public static string? LoadedVersion
	{
		get
		{
			if ( !IsAvailable ) return null;
			var v = Sdl3.GetVersion();
			return $"{v / 1_000_000}.{v / 1000 % 1000}.{v % 1000}";
		}
	}

	// The driver only applies when this is the process's first audio init.
	internal static void AcquireAudio( string? driver )
	{
		if ( !IsAvailable )
			throw new AudioDeviceException( $"SDL3 {PinnedVersion} not found: {Missing}" );

		lock ( _lock )
		{
			if ( _audioRefs == 0 && Sdl3.WasInit( Sdl3.InitAudio ) == 0 )
			{
				// Only a driver asked for is set; one this library set earlier is taken back, so SDL's own choice (and the
				// SDL_AUDIO_DRIVER environment variable) applies again.
				if ( driver is not null ) Sdl3.SetHint( Sdl3.HintAudioDriver, driver );
				else if ( _hintSet ) Sdl3.SetHint( Sdl3.HintAudioDriver, null );
				_hintSet = driver is not null;
			}

			if ( !Sdl3.InitSubSystem( Sdl3.InitAudio ) )
				throw new AudioDeviceException( $"SDL audio init failed: {Sdl3.GetError()}" );

			_audioRefs++;
		}
	}

	internal static void ReleaseAudio()
	{
		lock ( _lock )
		{
			if ( _audioRefs == 0 ) return;
			_audioRefs--;
			Sdl3.QuitSubSystem( Sdl3.InitAudio );
		}
	}

	static string ReadPinnedVersion() =>
		typeof( Sdl3Library ).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault( a => a.Key == "Sdl3Version" )?.Value ?? "unknown";
}

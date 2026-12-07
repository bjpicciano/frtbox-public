using System.Runtime.InteropServices;

namespace Frtbox.Box3D;

public static class Box3DLibrary
{
	public const string Name = "box3d";

	public const string LibraryPathVariable = "FRTBOX_BOX3D_LIBRARY";

	static readonly object gate = new();
	static nint handle;

	public static bool IsLoaded => handle != 0;

	public static bool Load( out string? failure )
	{
		lock ( gate )
		{
			failure = null;
			if ( handle != 0 ) return true;

			var path = Environment.GetEnvironmentVariable( LibraryPathVariable );
			var loaded = !string.IsNullOrEmpty( path )
				? NativeLibrary.TryLoad( path, out handle )
				: NativeLibrary.TryLoad( Name, typeof( Box3DLibrary ).Assembly, null, out handle ) || TryLoadFromNativeFolder();
			if ( loaded ) return true;

			failure = !string.IsNullOrEmpty( path )
				? $"Box3D at {path} ({LibraryPathVariable}) could not be loaded"
				: $"Box3D is not in the native folder: run python engine/Tools/NativeDeps/nativedeps.py fetch box3d --stage game/bin/{NativeFolder} (or set {LibraryPathVariable})";
			return false;
		}
	}

	static string NativeFolder => OperatingSystem.IsWindows() ? "win64" : OperatingSystem.IsMacOS() ? "osxarm64" : "linuxsteamrt64";

	// A load by name doesn't look in the native folder: only Windows has it on its search path (the launcher puts it there).
	static bool TryLoadFromNativeFolder()
	{
		var file = OperatingSystem.IsWindows() ? $"{Name}.dll" : OperatingSystem.IsMacOS() ? $"lib{Name}.dylib" : $"lib{Name}.so";
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			foreach ( var candidate in new[] { Path.Combine( dir.FullName, NativeFolder, file ), Path.Combine( dir.FullName, "bin", NativeFolder, file ) } )
				if ( File.Exists( candidate ) && NativeLibrary.TryLoad( candidate, out handle ) ) return true;
		}
		return false;
	}

	public static string Version
	{
		get
		{
			var v = B3.b3GetVersion();
			return $"{v.major}.{v.minor}.{v.revision}";
		}
	}
}

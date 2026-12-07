using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Steam.Native;

// No DllImport: a missing library or export is a logged "Steam not available", and the engine's own DllImport resolver (one per assembly) is left alone.
internal static class Library
{
	public static string FileName => OperatingSystem.IsWindows() ? "steam_api64.dll" : "libsteam_api.so";

	static string PlatformFolder => OperatingSystem.IsWindows() ? "win64" : "linuxsteamrt64";

	static readonly object Sync = new();
	static int state; // 0 not tried, 1 loaded, 2 unavailable
	static IntPtr handle;

	public static string Description { get; private set; }

	public static bool Load()
	{
		if ( state != 0 ) return state == 1;

		lock ( Sync )
		{
			if ( state != 0 ) return state == 1;

			var overridden = Environment.GetEnvironmentVariable( "FRTBOX_STEAM_API" );
			var candidates = Candidates( overridden, Path.GetDirectoryName( typeof( Library ).Assembly.Location ), Environment.CurrentDirectory );
			foreach ( var path in candidates )
			{
				if ( !File.Exists( path ) ) continue;
				if ( !NativeLibrary.TryLoad( path, out handle ) )
				{
					Description = $"{path} could not be loaded";
					continue;
				}

				var missing = Api.Resolve( handle );
				if ( missing is not null )
				{
					NativeLibrary.Free( handle );
					handle = IntPtr.Zero;
					Description = $"{path} is missing export {missing}: it is not the Steamworks SDK {Api.SdkVersion} redistributable";
					state = 2;
					return false;
				}

				Description = path;
				state = 1;
				return true;
			}

			Description = !string.IsNullOrEmpty( overridden )
				? Description ?? $"FRTBOX_STEAM_API is {overridden}, which doesn't exist"
				: Description ?? $"{FileName} not found (looked in {string.Join( ", ", candidates )}){(Frtbox.Backend.Runtime.PlayersBuild ? "" : "; run engine/Frtbox.Backend.Steam/fetch_deps.py")}";
			state = 2;
			return false;
		}
	}

	internal static string[] Candidates( string overridden, string moduleDir, string workingDir )
	{
		if ( !string.IsNullOrEmpty( overridden ) ) return [overridden];

		var paths = new System.Collections.Generic.List<string>();
		if ( !string.IsNullOrEmpty( moduleDir ) ) paths.Add( Path.GetFullPath( Path.Combine( moduleDir, "..", PlatformFolder, FileName ) ) );
		if ( !string.IsNullOrEmpty( workingDir ) ) paths.Add( Path.GetFullPath( Path.Combine( workingDir, "bin", PlatformFolder, FileName ) ) );
		return [.. paths.Distinct( StringComparer.OrdinalIgnoreCase )];
	}
}

internal readonly unsafe struct Utf8 : IDisposable
{
	public readonly byte* Ptr;

	public Utf8( string value )
	{
		Ptr = value is null ? null : (byte*)Marshal.StringToCoTaskMemUTF8( value );
	}

	public void Dispose()
	{
		if ( Ptr != null ) Marshal.FreeCoTaskMem( (IntPtr)Ptr );
	}

	public static string Read( byte* value ) => value == null ? null : Marshal.PtrToStringUTF8( (IntPtr)value );

	public static string Read( byte* value, int capacity )
	{
		if ( value == null ) return null;
		var length = new ReadOnlySpan<byte>( value, capacity ).IndexOf( (byte)0 );
		return System.Text.Encoding.UTF8.GetString( value, length < 0 ? capacity : length );
	}
}

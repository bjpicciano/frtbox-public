using System.IO;

namespace Borealis.Slang;

public static partial class SurfaceDeclarations
{
	/// <summary>
	/// Told once for each surface whose layout can't be had, where no Slang is installed (an export) and no
	/// compiled record holds it: its materials then have no inputs, so no textures.
	/// </summary>
	public static Action<string> Warning { get; set; }

	/// <summary>The engine's native folder above <paramref name="start"/> (<c>game/bin/win64</c>), Slang in it or not.</summary>
	static string FindNative( string start )
	{
		for ( var folder = start; folder is not null; folder = Path.GetDirectoryName( folder ) )
		{
			foreach ( var native in new[] { "win64", "linuxsteamrt64", "osxarm64" } )
			{
				var candidate = Path.Combine( folder, "bin", native );
				if ( Directory.Exists( Path.Combine( candidate, "..", "..", "core", "shaders" ) ) && Directory.Exists( candidate ) ) return candidate;
			}
		}

		return null;
	}
}

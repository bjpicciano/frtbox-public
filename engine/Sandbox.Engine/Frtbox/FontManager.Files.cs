using SkiaSharp;

namespace Sandbox;

internal partial class FontManager
{
	// The face each file on disk gave, so a file the menu and the game both mount (core's fonts) is parsed once while that face is loaded
	readonly Dictionary<string, (string family, int weight, int width, SKFontStyleSlant slant)> _loadedFiles = new( StringComparer.OrdinalIgnoreCase );

	private void Load( BaseFileSystem fileSystem, string path )
	{
		var file = fileSystem.GetFullPath( path );
		if ( file is not null )
		{
			lock ( _loadedFonts )
			{
				if ( _loadedFiles.TryGetValue( file, out var loaded ) && _loadedFonts.ContainsKey( loaded ) ) return;
			}
		}

		Load( fileSystem.OpenRead( path ), file );
	}
}

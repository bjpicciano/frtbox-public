using Borealis.Source2.Materials;
using Borealis.Source2.Models;
using Borealis.Source2.World;

namespace Borealis.Source2;

#pragma warning disable CS1591

// Called from the renderer's loading workers on any thread; a missing path is null, never an exception.
public interface IContentSource
{
	// The path may end in _c, as materials and scenes name it.
	ModelFile LoadModel( string path );

	MaterialFile LoadMaterial( string path );

	// topMip may be TextureFile.Tail: only the coarse mips texture streaming keeps resident.
	TextureFile LoadTexture( string path, int topMip );

	// Holds few or no pixels: a source that remembers what it made answers without making it again.
	TextureFile DescribeTexture( string path ) => LoadTexture( path, TextureFile.Tail );

	WorldFile LoadWorld( string path ) => null;
}

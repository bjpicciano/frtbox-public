using Borealis.Vulkan;
using Borealis.Source2;
using Borealis.Source2.Materials;

namespace Borealis.Backend;

public sealed partial class BackendDevice
{
	/// <summary>
	/// A texture file written again in place (a bake's, reloaded): the whole copy loaded for <paramref name="path"/> follows it.
	/// Of the same shape, the new image takes the old one's place under its handle and bindless index, so what draws with it
	/// draws the new one. Of another (a probe baked at another resolution), the path gets a copy made from the file, which what
	/// asks for the path again draws, and the old copy goes once no view holds it. True when the path has a new copy.
	/// </summary>
	internal bool Rewritten( string path )
	{
		BackendTexture loaded;
		lock ( loadedTextures )
		{
			if ( !loadedTextures.TryGetValue( path, out var texture ) || texture is not BackendTexture { Stream: null } whole ) return false;
			loaded = whole;
		}

		if ( TextureStreamer.ReadWhole( Content, path ) is not { } file ) return false;
		try
		{
			if ( file.Format == Format.Unknown ) return false;
			var image = file.Create( Gpu, path );
			var (now, next) = (Gpu.InfoOf( loaded.Handle ), Gpu.InfoOf( image ));
			if ( now.Format == next.Format && now.Dimension == next.Dimension && now.Layers == next.Layers && now.Samples == next.Samples && now.Usage == next.Usage
				&& now.Width == next.Width && now.Height == next.Height && now.Depth == next.Depth && now.Mips == next.Mips )
			{
				loaded.Swap( image );
				return false;
			}

			Gpu.Destroy( image );

#pragma warning disable CA2000 // The path's from here on, or disposed below
			var made = Make( path, false, file, default, default );
#pragma warning restore CA2000
			if ( made is null ) return false;
			made.LoadedPath = path;

			GpuTexture retired = null;
			lock ( loadedTextures )
			{
				// Let go of meanwhile, or loaded again: the new copy isn't the path's
				if ( !ReferenceEquals( loadedTextures.GetValueOrDefault( path ), loaded ) ) retired = made;
				else
				{
					loadedTextures[path] = made;
					if ( LetGoOfLoaded( loaded ) ) retired = loaded;
				}
			}

			retired?.Dispose();
			return retired != made;
		}
		finally
		{
			file.Release();
		}
	}
}

using Borealis.Source2.Materials;
using NativeEngine;

namespace Sandbox;

// In place of upstream's EngineTextureServices.Compiled.cs, which reads a compiled .vtex: the content source's texture by the same name describes it
internal static partial class EngineTextureServices
{
	internal static TextureFileDescription ReadDescription( string path )
	{
		if ( Borealis.ContentSource.Default is not { } content ) return null;
		TextureFile file;
		try
		{
			file = content.DescribeTexture( path );
		}
		catch ( Exception e ) when ( e is System.IO.IOException or UnauthorizedAccessException )
		{
			return null;
		}

		return file is null ? null : new( DescriptionOf( file ), file.Sheet );
	}

	static CTextureDesc? DescriptionOf( TextureFile file )
	{
		if ( file.Width < 1 || file.Height < 1 ) return null;
		var flags = file.Dimension switch
		{
			Borealis.Vulkan.TextureDimension.TextureCube => RuntimeTextureSpecificationFlags.TSPEC_CUBE_TEXTURE,
			Borealis.Vulkan.TextureDimension.TextureCubeArray => RuntimeTextureSpecificationFlags.TSPEC_CUBE_TEXTURE | RuntimeTextureSpecificationFlags.TSPEC_TEXTURE_ARRAY,
			Borealis.Vulkan.TextureDimension.Texture2DArray => RuntimeTextureSpecificationFlags.TSPEC_TEXTURE_ARRAY,
			Borealis.Vulkan.TextureDimension.Texture3D => RuntimeTextureSpecificationFlags.TSPEC_VOLUME_TEXTURE,
			_ => default,
		};
		var cube = (flags & RuntimeTextureSpecificationFlags.TSPEC_CUBE_TEXTURE) != 0;
		var depth = file.Dimension == Borealis.Vulkan.TextureDimension.Texture3D ? file.Depth : cube ? Math.Max( file.Slices / 6, 1 ) : file.Slices;
		return new CTextureDesc
		{
			m_nWidth = (short)file.Width,
			m_nHeight = (short)file.Height,
			m_nDepth = (short)depth,
			m_nNumMipLevels = (short)file.Mips,
			m_nImageFormat = BorealisVulkanRenderBackend.ImageFormatOf( file.Format ) ?? ImageFormat.RGBA8888,
			m_nFlags = flags,
		};
	}
}

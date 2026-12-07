using NativeEngine;

namespace Sandbox;

public partial class Texture
{
	/// <summary>
	/// Made by <see cref="Create(string, bool, TextureBuilder, IntPtr, int)"/> as a texture of its own: its description is
	/// what it was made with.
	/// </summary>
	bool describedAtCreation;

	/// <summary>
	/// Its description as Source 2 makes one from a creation config (<c>CRenderDeviceBase::FindOrCreateTexture2</c>): the
	/// config's size, format and flags, with what generating mips needs where it has mips and isn't given all of them.
	/// </summary>
	internal static CTextureDesc DescriptionOf( in TextureCreationConfig_t config, int dataSize )
	{
		var desc = new CTextureDesc
		{
			m_nWidth = config.m_nWidth,
			m_nHeight = config.m_nHeight,
			m_nDepth = config.m_nDepth,
			m_nNumMipLevels = config.m_nNumMipLevels,
			m_nDecodeFlags = config.m_nDecodeFlags,
			m_nImageFormat = config.m_nImageFormat,
			m_nFlags = config.m_nFlags,
			m_nDisplayRectWidth = config.m_nDisplayRectWidth,
			m_nDisplayRectHeight = config.m_nDisplayRectHeight,
			m_nMotionVectorsMaxDistanceInPixels = config.m_nMotionVectorsMaxDistanceInPixels,
		};

		var alreadyHasMipsAndIsStatic = config.m_nUsage == TextureUsage.TEXTURE_USAGE_STATIC && dataSize == MemorySize( desc );
		if ( desc.m_nNumMipLevels > 1 && !alreadyHasMipsAndIsStatic )
			desc.m_nFlags |= RuntimeTextureSpecificationFlags.TSPEC_TEXTURE_GEN_MIP_MAPS | RuntimeTextureSpecificationFlags.TSPEC_RENDER_TARGET | RuntimeTextureSpecificationFlags.TSPEC_RENDER_TARGET_SAMPLEABLE;

		return desc;
	}

	/// <summary>Bytes of a texture with every mip and slice, as Source 2 sizes it (<c>ComputeTextureMemorySize</c>).</summary>
	static long MemorySize( in CTextureDesc desc )
		=> (long)desc.ArrayCount * ImageLoader.GetMemRequired( desc.m_nWidth, desc.m_nHeight, desc.Depth, desc.m_nNumMipLevels, desc.m_nImageFormat );

	/// <summary>
	/// f&amp;rtbox: no compiled <c>.vtex</c> is read: the content source's texture by the same name describes it. None for a texture made at run time.
	/// </summary>
	sealed class CompiledHeader( Borealis.Source2.Materials.TextureFile file )
	{
		public Borealis.Source2.Materials.TextureFile File { get; } = file;
	}

	CompiledHeader FileHeader
	{
		get
		{
			if ( MadeAtRunTime || describedAtCreation ) return null;
			var name = SourceName ?? ResourcePath;
			if ( string.IsNullOrEmpty( name ) || Borealis.Source2.ContentFiles.DefaultSource is not { } content ) return null;
			try
			{
				return content.DescribeTexture( name ) is { } file ? new CompiledHeader( file ) : null;
			}
			catch ( Exception e ) when ( e is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException )
			{
				return null;
			}
		}
	}

	/// <summary>The compiled file a loaded texture came from: its path, else the resource name it was loaded by.</summary>
	internal string FilePath()
	{
		var path = ResourcePath;
		if ( string.IsNullOrEmpty( path ) || !path.EndsWith( ".vtex", StringComparison.OrdinalIgnoreCase ) )
			path = SourceName;

		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( path.EndsWith( ".vtex_c", StringComparison.OrdinalIgnoreCase ) ) path = path[..^2];
		return path.EndsWith( ".vtex", StringComparison.OrdinalIgnoreCase ) ? path : null;
	}

	static CTextureDesc? DescriptionOf( CompiledHeader header )
	{
		var file = header.File;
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

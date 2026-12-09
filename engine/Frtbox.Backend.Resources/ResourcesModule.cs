using System;
using System.IO;
using System.Linq;
using Borealis.Source2;
using Frtbox.Backend.FileSystem;
using Frtbox.Backend.Resources.Content;
using Borealis.Slang;

namespace Frtbox.Backend.Resources;

internal sealed class ResourcesModule : IBackendModule
{
	internal static ImportedContent Content { get; private set; }

	// Materials made ahead of being asked for only for a game or the editor: nothing draws on a dedicated server, and a tool or a test loads what it asks for
	internal static bool MaterialsAhead => (Runtime.Mode & (HostMode.Server | HostMode.Tool | HostMode.Test)) == 0;

	public void Initialize()
	{
		Content = new ImportedContent( () => Importers.Current, Runtime.Log );
		ContentFiles.DefaultSource = Content;
		ResourceLibrary.Register( ResourceKind.Model, new ModelFactory() );
		ResourceLibrary.Register( ResourceKind.Material, new MaterialFactory() );
		ResourceLibrary.Register( ResourceKind.Texture, new TextureFactory() );
		ResourceReloads.Reloading += Importers.Renew;
		ResourceReloads.Reloading += Content.ForgetDescriptions;
		// A material made ahead also read its shader and textures, which no loaded resource may list, from the roots of then
		ResourceReloads.SourcesChanged += _ => Content.ForgetMaterialsAhead();
		FullFileSystem.Changed += Content.ForgetMaterialsAhead;
		FullFileSystem.Changed += ShaderIncludeRoots;
		FullFileSystem.Changed += () =>
		{
			if ( MaterialsAhead ) Content.WarmMaterials( FullFileSystem.SearchPaths.Where( p => !p.IsCloud && !IsEngineRoot( p.FullPath ) ).Select( p => p.FullPath ) );
		};
		Core.Engine.ShuttingDown += Content.StopWarming;
		Frtbox.Backend.Render.BlockDecoding.Bc7 = DecodeBc7;
		Frtbox.Backend.Render.BlockDecoding.EncodeBc7 = EncodeBc7;
		Frtbox.Backend.Render.BlockDecoding.Exr = DecodeExr;
	}

	// The engine's own content: hundreds of materials a game mostly never draws, each warmed reading its shader and images
	static bool IsEngineRoot( string folder )
	{
		var full = Path.TrimEndingDirectorySeparator( Path.GetFullPath( folder ) );
		return Frtbox.Assets.Paths.AssetRoots.EngineMountOrder( Core.Platform.GameFolder ).Any( r => string.Equals( Path.TrimEndingDirectorySeparator( r.FullPath ), full, StringComparison.OrdinalIgnoreCase ) );
	}

	static float[] DecodeExr( ReadOnlySpan<byte> file, out int width, out int height )
	{
		width = height = 0;
		try
		{
			var image = Frtbox.Import.Textures.TextureImporter.Decode( file.ToArray(), "exr" );
			(width, height) = (image.Width, image.Height);
			if ( image.Floats is { } floats ) return floats;
			var bytes = image.Bytes;
			var rgba = new float[bytes.Length];
			for ( int i = 0; i < bytes.Length; i++ ) rgba[i] = bytes[i] / 255f;
			return rgba;
		}
		catch ( Exception e ) when ( e is InvalidDataException or DllNotFoundException )
		{
			return null;
		}
	}

	static byte[] DecodeBc7( ReadOnlySpan<byte> blocks, int width, int height )
	{
		if ( !Frtbox.Import.Textures.BlockCompression.Available ) return null;
		try { return Frtbox.Import.Textures.BlockCompression.DecodeBc7( blocks, width, height ); }
		catch ( InvalidDataException ) { return null; }
	}

	// A band of four rows at a time on every core: a baked lightmap is a million blocks in one image
	static byte[] EncodeBc7( byte[] rgba, int width, int height, bool perceptual )
	{
		if ( !Frtbox.Import.Textures.BlockCompression.Available || rgba is null || rgba.Length < (long)width * height * 4 ) return null;
		int bands = (height + 3) / 4, band = (width + 3) / 4 * 16;
		var blocks = new byte[(long)bands * band];
		System.Threading.Tasks.Parallel.For( 0, bands, b =>
		{
			var rows = Math.Min( 4, height - b * 4 );
			Frtbox.Import.Textures.BlockCompression.EncodeBc7( rgba.AsSpan( b * 4 * width * 4, rows * width * 4 ), width, rows, perceptual ).CopyTo( blocks, (long)b * band );
		} );
		return blocks;
	}

	// Includes resolve against what is mounted now, later mounts first: the renderer's own roots are taken once, before any game mounts.
	static void ShaderIncludeRoots()
	{
		var core = Path.Combine( Core.Platform.GameFolder, "core" );
		var roots = ResourceRoots.MountOrder().Select( r => r.FullPath ).Reverse()
			.Where( r => !string.Equals( Path.TrimEndingDirectorySeparator( Path.GetFullPath( r ) ), Path.GetFullPath( core ), StringComparison.OrdinalIgnoreCase ) ).ToList();
		if ( roots.SequenceEqual( SlangCompiler.ContentRoots, StringComparer.OrdinalIgnoreCase ) ) return;
		SlangCompiler.ContentRoots = roots;
		Borealis.Source2.Shaders.ShaderLibrary.SearchChanged();
		Runtime.Diagnostic( $"shaders include from: {string.Join( ", ", roots )}" );
	}
}

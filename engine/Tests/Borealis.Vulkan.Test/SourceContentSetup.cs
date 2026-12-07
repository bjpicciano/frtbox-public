using System.Runtime.CompilerServices;

namespace BorealisVulkanTests;

static class SourceContentSetup
{
#pragma warning disable CA2255 // A test assembly is only ever loaded by its test host, which is what this is for
	[ModuleInitializer]
	internal static void Begin()
#pragma warning restore CA2255
	{
		if ( Fixtures.Core is not { } core ) return;

		// Slang loads its downstream compilers (slang-glslang, which holds spirv-opt) beside itself, from the game's native folder
		Borealis.Backend.OfflineShaders.UseNativeFolder( System.IO.Path.GetDirectoryName( core ) );

		// Nothing here reads compiled content: models, materials and textures come from their source files through the importer
		if ( Frtbox.Import.Native.AssetLib.TryLocate() is null ) return;

		// Made on first use, so the order of this assembly's module initializers doesn't matter to it
		var importer = new Lazy<Frtbox.Import.AssetImporter>( () => new Frtbox.Import.AssetImporter( Frtbox.Assets.Paths.AssetRoots.FromMountOrder( [new Frtbox.Assets.Paths.AssetRoot( "core", core )] ) ) );
		Borealis.Source2.ContentFiles.DefaultSource = new Frtbox.Backend.Resources.Content.ImportedContent( () => importer.Value, Console.WriteLine );
		AppDomain.CurrentDomain.ProcessExit += ( _, _ ) =>
		{
			if ( importer.IsValueCreated ) importer.Value.Dispose();
		};
	}
}

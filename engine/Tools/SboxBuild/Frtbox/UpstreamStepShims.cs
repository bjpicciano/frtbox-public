using Microsoft.Extensions.FileSystemGlobbing;
using static Facepunch.Constants;

namespace Facepunch.Steps;

internal static class UploadBuildArtifacts
{
	private static readonly string[] IncludeGlobs =
	{
		"*.exe",
		"sbox",
		"sbox-dev",
		"sbox-launcher",
		"sbox-server",
		"benchmark",
		".version",
		"thirdpartylegalnotices.txt",
		"thirdpartylegalnotices/**",
		"bin/win64/**",
		"bin/linuxsteamrt64/**",
		"bin/osxarm64/**",
		"bin/managed/**",
		"bin/assettypes.txt",
		"addons/**",
		"core/**",
		"config/**",
		"editor/**",
		"mounts/**",
		"samples/**",
		"templates/**"
	};

	// Steam's '*' crosses path separators, so the depot's FileExclusion entries map to '**' globs here.
	private static readonly string[] ExcludeGlobs =
	{
		"**/*.pdb",
		"**/*.dbg",

		"**/*.psd",
		"**/*.exr",
		"**/*.tif",
		"**/*.tiff",
		"**/*.vtex",
		"**/*.fbx",
		"**/*.dmx",
		"**/*.ma",
		"**/*.max",
		"**/*.lxo",
		"**/*.vmdl",
		"**/*.vmat",

		"**/obj/**",
		"**/*.sln",
		"**/*.csproj",
		"**/*.codegen",
		"**/.intermediate/**",
		"**/.sbox/**",
		"**/.vs/**",
		"**/*.code-workspace",
		"**/unittest/**",
		"addons/*/Properties/**",

		"**/materials/**/*.txt",

		"core/**/*.meta",
		"core/debug/**/*.tga",
		"core/dev/**/*.tga",
		"core/materials/default/**/*.png",
		"core/materials/dev/**/*.png",
		"core/materials/editor/**/*.png",
		"core/materials/models/**/*.png",
		"core/materials/postprocess/**/*.png",
		"core/materials/tools/new/**/*.png",
		"core/textures/**/*.png",

		"core/sounds/**/*.sound",
		"core/sounds/ambience/**/*.wav",
		"core/sounds/footsteps/**/*.wav",
		"core/sounds/impacts/**/*.wav",
		"core/sounds/physics/**/*.wav",
		"core/sounds/water/**/*.wav",

		// Shader source - explicitly not allowed to ship
		"core/shaders/ambient_cube.fxc",
		"core/shaders/baked_lighting_constants.fxc",
		"core/shaders/bump_strength.fxc",
		"core/shaders/encoded_normals.fxc",
		"core/shaders/ffd.fxc",
		"core/shaders/instancing.fxc",
		"core/shaders/irradiance_probe_lighting.fxc",
		"core/shaders/irradiance_volume.fxc",
		"core/shaders/light_probe_volume.fxc",
		"core/shaders/math_general.fxc",
		"core/shaders/mathlib_base.fxc",
		"core/shaders/morph.fxc",
		"core/shaders/octohedral_encoding.fxc",
		"core/shaders/parallax_occlusion.fxc",
		"core/shaders/pcss.fxc",
		"core/shaders/post_process_common.fxc",
		"core/shaders/quad_overdraw_ps.fxc",
		"core/shaders/sheet_sampling.fxc",
		"core/shaders/sky.fxc",
		"core/shaders/ssbump.fxc",
		"core/shaders/transform_buffer.fxc",
		"core/shaders/volumetric_fog.fxc",
		"core/shaders/vs_decompress.fxc",

		// The private VFX sources gone from core; the names the engine's Slang shaders took since (skin.shader, ...) ship
		"core/shaders/complex.shader",
		"core/shaders/generic.shader",
		"core/shaders/simple.shader",

		"addons/**/*.tga",
		"addons/content/**/*.png",
		"addons/content/**/*.meta",
		"addons/citizen/Assets/models/**/*_color.png",
		"addons/citizen/Assets/models/**/*_normal.png",
		"addons/citizen/Assets/models/**/*_bentnormal.png",
		"addons/citizen/Assets/models/**/*_depth.png",
		"addons/citizen/Assets/models/**/*_translucency.png",
		"addons/citizen/Assets/models/**/*_alpha.png",
		"addons/citizen/Assets/models/**/*_opacity.png",
		"addons/citizen/Assets/models/**/*_specular.png",
		"addons/citizen/Assets/models/**/*_direction.png",
		"addons/citizen/Assets/models/**/*_rough.png",
		"addons/citizen/Assets/models/**/*_roughness.png",
		"addons/citizen/Assets/models/**/*_ao.png",
		"addons/citizen/Assets/models/**/*_ambient.png",
		"addons/citizen/Assets/models/**/*_metal.png"
	};

	internal static List<(string EntryPath, string AbsolutePath)> CollectRunnableFiles( string repoRoot )
	{
		var gameRoot = Path.Combine( repoRoot, "game" );
		if ( !Directory.Exists( gameRoot ) )
			return new List<(string, string)>();

		var matcher = new Matcher( StringComparison.OrdinalIgnoreCase );
		matcher.AddIncludePatterns( IncludeGlobs );
		matcher.AddExcludePatterns( ExcludeGlobs );

		var files = new List<(string EntryPath, string AbsolutePath)>();
		foreach ( var absolutePath in matcher.GetResultsInFullPath( gameRoot ) )
		{
			// Entry paths stay relative to the repo root so extracting yields a game/ folder.
			var entry = ToForwardSlash( Path.GetRelativePath( repoRoot, absolutePath ) );
			files.Add( (entry, absolutePath) );
		}

		return files;
	}

	static string ToForwardSlash( string path ) => path.Replace( '\\', '/' );
}

internal static class BorealisRenderTests
{
	internal static string FindLavapipe( string root )
	{
		var env = Environment.GetEnvironmentVariable( "LAVAPIPE_ICD" );
		if ( !string.IsNullOrEmpty( env ) && File.Exists( Path.GetFullPath( env ) ) ) return Path.GetFullPath( env );
		Log.Error( "Set LAVAPIPE_ICD to an lvp_icd.json to run Borealis.Vulkan.Test on Lavapipe." );
		return null;
	}
}

// Upstream's download of Facepunch's third-party builds, of which upstream code still asks for the runtime and ICU: the stock ones are
// staged from the SDK running this build instead (BuildManaged.StageRuntime), and nothing is downloaded
internal static class DownloadThirdParty
{
	internal static ExitCode RestoreRuntime() => BuildManaged.StageRuntime( Directory.GetCurrentDirectory() ) ? ExitCode.Success : ExitCode.Failure;

	internal static void CopyLinuxIcu( string destination, string[] except )
	{
		var icu = Path.Combine( AppContext.BaseDirectory, "icu", "linux-x64" );
		foreach ( var file in Directory.EnumerateFiles( icu ) )
		{
			if ( except.Contains( Path.GetFileName( file ) ) ) continue;
			File.Copy( file, Path.Combine( destination, Path.GetFileName( file ) ), true );
		}
	}
}

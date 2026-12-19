using static Facepunch.Constants;

namespace Facepunch.Steps;

internal class BuildShaders( bool seed = false )
{
	internal ExitCode Run()
	{
		// Upstream seeds from the compiled shaders Facepunch publishes; nothing here downloads from their servers
		if ( seed )
			Log.Warning( "--seed: there are no published shaders to start from here, compiling them all." );

		if ( !Backend.CanCompileShaders )
		{
			Log.Info( $"Skipping shader compile: {Backend.NoShaderCompiler}." );
			return ExitCode.Success;
		}

		return Compile();
	}

	// For upstream's BuildContent, which seeds from the shaders Facepunch publishes and verifies the drawing shaders compiled
	// beside their sources: nothing is downloaded, and the compiles go to the caches (CompileSlang), so only the includes are checked
	internal static void Seed() => Log.Warning( "--seed: there are no published shaders to start from here, compiling them all." );

	internal static bool Verify( string gameDir ) => CheckShaderIncludes.Check( Directory.GetCurrentDirectory() );

	private ExitCode Compile() => BuildDisplay.Run( "Build shaders", () =>
	{
		try
		{
			string rootDir = Directory.GetCurrentDirectory();
			string gameDir = Path.Combine( rootDir, "game" );
			// Named for the assembly, which is cased: Windows did not care, Linux does. The apphost
			// carries no extension there either.
			string shaderCompilerPath = Path.Combine( gameDir, "bin", "managed",
				OperatingSystem.IsWindows() ? "ShaderCompiler.exe" : "ShaderCompiler" );

			// Verify shader compiler exists
			if ( !File.Exists( shaderCompilerPath ) )
			{
				Log.Error( $"Error: Shader compiler executable not found at {shaderCompilerPath}" );
				return ExitCode.Failure;
			}

			CompileSlang( shaderCompilerPath, gameDir );
			return CheckShaderIncludes.Check( rootDir ) ? ExitCode.Success : ExitCode.Failure;
		}
		catch ( Exception ex )
		{
			Log.Error( $"Shader compilation failed with error: {ex}" );
			return ExitCode.Failure;
		}
	} );

	/// <summary>
	/// Borealis's Slang shaders compiled ahead of the game into the caches the device's compilers read (<c>ShaderCompiler -slang -cache</c>),
	/// so a client compiles none of the engine's shaders. A failure only warns: Borealis.Vulkan compiles what's missing in game.
	/// </summary>
	void CompileSlang( string shaderCompilerPath, string gameDir )
	{
		BuildDisplay.Status( "Compile Slang shaders" );
		var store = Path.Combine( Frtbox.QtGlueInstall.DepsRoot(), "shadercache-store" );
		var success = Utility.RunProcess( shaderCompilerPath, $"-slang -cache -store \"{store}\"", gameDir, onDataReceived: ( sender, e ) =>
		{
			if ( e.Data == null ) return;
			if ( !BuildDisplay.IsActive ) Log.Info( e.Data );
			if ( e.Data.StartsWith( "Slang caches:", StringComparison.Ordinal ) ) GitHubActions.Note( e.Data );
		} );

		if ( !success ) Log.Warning( "Some Slang shaders didn't compile offline; Borealis.Vulkan compiles those in game." );
	}
}

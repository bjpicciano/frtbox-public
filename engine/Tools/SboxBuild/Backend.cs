namespace Facepunch;

internal static class Backend
{
	internal static bool CanRunEngineTests
	{
		get
		{
			var root = Directory.GetCurrentDirectory();
			var routes = Path.Combine( root, "engine", "backends.json" );
			if ( !File.Exists( routes ) || !File.Exists( Path.Combine( root, "game", "bin", "managed", "Frtbox.Backend.dll" ) ) )
				return false;

			var config = global::Facepunch.InteropGen.BackendConfig.Load( Path.Combine( root, "engine" ) );
			return config.For( "engine" ) is { IsManaged: true, Assembly: "Frtbox.Backend" };
		}
	}

	internal const string NotBuilt = "the managed backend isn't built (engine/backends.json routes engine.def to it; game/bin/managed/Frtbox.Backend.dll)";

	internal static bool CanCompileShaders
	{
		get
		{
			var game = Path.Combine( Directory.GetCurrentDirectory(), "game" );
			var native = OperatingSystem.IsWindows() ? Path.Combine( "win64", "slang.dll" ) : Path.Combine( "linuxsteamrt64", "libslang.so" );
			return File.Exists( Path.Combine( game, "bin", native ) )
				&& File.Exists( Path.Combine( game, "bin", "managed", OperatingSystem.IsWindows() ? "ShaderCompiler.exe" : "ShaderCompiler" ) );
		}
	}

	internal const string NoShaderCompiler = "the shader compiler isn't built or Slang isn't staged in game/bin";

	internal static bool CompilesContent => false;

	internal const string NoContentCompile = "resources load from their source files on this engine, so nothing is compiled to _c";

	internal static Constants.ExitCode BuildContent( string root = null, bool force = false )
	{
		if ( CompilesContent ) return new Steps.BuildContent( root, force ).Run();
		Log.Info( $"Skipping content build: {NoContentCompile}." );
		return Constants.ExitCode.Success;
	}

	internal static bool CanBuildAddons => File.Exists( Path.Combine( Directory.GetCurrentDirectory(), "game", OperatingSystem.IsWindows() ? "frtbox-dev.exe" : "frtbox-dev" ) );

	internal const string NoEditorLauncher = "the editor launcher (game/frtbox-dev) isn't built";
}

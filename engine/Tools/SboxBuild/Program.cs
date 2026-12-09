using System;
using System.Diagnostics;
using System.CommandLine;
using System.CommandLine.Invocation;
using Facepunch.Steps;
using static Facepunch.Constants;

namespace Facepunch;

/// <summary>
/// Main entry point for the SboxBuild tool
/// </summary>
internal class Program
{
	static int Main( string[] args )
	{
		var rootCommand = new RootCommand( "sboxbuild - Build and test tool for f&rtbox\n\nRun this from the repo root." );

		// Compound commands (handle multiple related steps with flags)
		AddBuildCommand( rootCommand );
		AddBootstrapCommand( rootCommand );
		AddFormatCommand( rootCommand );

		// Individual step commands
		AddBuildContentCommand( rootCommand );
		Frtbox.FrtboxCommands.AddTestCommand( rootCommand );
		AddBuildShadersCommand( rootCommand );
		AddCheckShaderIncludesCommand( rootCommand );
		AddValveLinesCommand( rootCommand );
		AddShaderStatsCommand( rootCommand );
		AddGenerateSolutionsCommand( rootCommand );
		AddWriteVersionCommand( rootCommand );
		AddNvPatchCommand( rootCommand );
		AddBuildAddonsCommand( rootCommand );
		AddBuildMountCommand( rootCommand );
		AddSummaryCommand( rootCommand );

		Frtbox.FrtboxCommands.Register( rootCommand );

		var timer = Stopwatch.StartNew();
		var result = rootCommand.Invoke( args );
		var exitCode = result != 0 ? result : Environment.ExitCode;

		GitHubActions.EndGroup();
		GitHubActions.RecordStep( args.FirstOrDefault(), timer.Elapsed, exitCode == 0 );
		return exitCode;
	}

	// ── Compound commands ─────────────────────────────────────────────────────

	private static void AddBuildCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "build", "Build managed & native code" );

		var configOption = new Option<BuildConfiguration>( "--config",
			getDefaultValue: () => BuildConfiguration.Developer );
		var cleanOption = new Option<bool>( "--clean", getDefaultValue: () => false );
		var skipNativeOption = new Option<bool>( "--skip-native", getDefaultValue: () => false );
		var skipManagedOption = new Option<bool>( "--skip-managed", getDefaultValue: () => false );
		var nvpatchOption = new Option<bool>( "--nvpatch",
			description: "Apply NvPatch to the game executables once they're built",
			getDefaultValue: () => false );
		var writeVersionOption = new Option<bool>( "--write-version",
			description: "Stamp game/.version with this build's version first, as write-version does",
			getDefaultValue: () => false );

		cmd.AddOption( configOption );
		cmd.AddOption( cleanOption );
		cmd.AddOption( skipNativeOption );
		cmd.AddOption( skipManagedOption );
		cmd.AddOption( nvpatchOption );
		cmd.AddOption( writeVersionOption );

		cmd.SetHandler( ( BuildConfiguration config, bool clean, bool skipNative, bool skipManaged, bool nvpatch, bool writeVersion ) =>
		{
			GitHubActions.Title = skipNative == skipManaged ? "Build" : skipNative ? "Managed" : "Native";

			var result = writeVersion ? new WriteVersion().Run() : ExitCode.Success;
			if ( result == ExitCode.Success )
				result = Build.Run( config, clean, skipNative, skipManaged );
			if ( result == ExitCode.Success && nvpatch )
				result = new NvPatch().Run();

			Environment.ExitCode = (int)result;
		}, configOption, cleanOption, skipNativeOption, skipManagedOption, nvpatchOption, writeVersionOption );

		rootCommand.Add( cmd );
	}

	private static void AddBootstrapCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "bootstrap", "Set up a full or public source distribution for development" );
		var verboseOption = new Option<bool>( "--verbose", description: "Show full build output instead of only progress and final diagnostics" );
		cmd.AddOption( verboseOption );
		cmd.SetHandler( ( bool verbose ) =>
		{
			Environment.ExitCode = (int)Bootstrap.Run( verbose );
		}, verboseOption );
		rootCommand.Add( cmd );
	}

	private static void AddFormatCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "format", "Format all code" );
		var verifyOption = new Option<bool>( "--verify",
			description: "Verify compliance without changes",
			getDefaultValue: () => false );
		cmd.AddOption( verifyOption );
		cmd.SetHandler( ( bool verify ) =>
		{
			Environment.ExitCode = (int)FormatAll.Run( verify );
		}, verifyOption );
		rootCommand.Add( cmd );
	}

	// ── Individual step commands ──────────────────────────────────────────────

	private static void AddBuildContentCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "build-content", "Build game content" );
		var rootOption = new Option<string>( "--root", description: "Only build the content root at this path under game/, with whatever it reads from the others", getDefaultValue: () => null );
		var forceOption = new Option<bool>( "--force", description: "Compile everything again, current or not", getDefaultValue: () => false );
		cmd.AddOption( rootOption );
		cmd.AddOption( forceOption );
		cmd.SetHandler( ( string root, bool force ) => Environment.ExitCode = (int)Backend.BuildContent( root, force ), rootOption, forceOption );
		rootCommand.Add( cmd );
	}

	private static void AddTestCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "test", "Run tests" );
		var noBuildOption = new Option<bool>( "--no-build",
			description: "Skip building before running tests (assumes projects are already built)",
			getDefaultValue: () => false );
		var filterOption = new Option<string>( "--filter",
			description: "dotnet test filter expression, e.g. TestCategory!=LiveBackend",
			getDefaultValue: () => null );
		var lavapipeOption = new Option<bool>( "--lavapipe",
			description: "Also run Borealis.Vulkan.Test, on Lavapipe (Mesa's CPU Vulkan driver), with a device required",
			getDefaultValue: () => false );
		var skipBorealisOption = new Option<bool>( "--skip-borealis",
			description: "Leave out Borealis's own tests (Borealis.Test, Borealis.Vulkan.Test), as CI does",
			getDefaultValue: () => false );
		cmd.AddOption( noBuildOption );
		cmd.AddOption( filterOption );
		cmd.AddOption( lavapipeOption );
		cmd.AddOption( skipBorealisOption );
		cmd.SetHandler( ( bool noBuild, string filter, bool lavapipe, bool skipBorealis ) =>
		{
			Environment.ExitCode = (int)new Test( noBuild, filter, lavapipe, skipBorealis ).Run();
		}, noBuildOption, filterOption, lavapipeOption, skipBorealisOption );
		rootCommand.Add( cmd );
	}

	private static void AddBuildShadersCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "build-shaders", "Build shaders" );
		var forcedOption = new Option<bool>( "--forced",
			description: "Kept for scripts: Slang compiles are skipped only when every input is unchanged",
			getDefaultValue: () => false );
		var seedOption = new Option<bool>( "--seed",
			description: "Start from the newest published compiled shaders, so only changed shaders compile",
			getDefaultValue: () => false );
		cmd.AddOption( forcedOption );
		cmd.AddOption( seedOption );
		cmd.SetHandler( ( bool _, bool seed ) =>
		{
			Environment.ExitCode = (int)new BuildShaders( seed ).Run();
		}, forcedOption, seedOption );
		rootCommand.Add( cmd );
	}

	private static void AddCheckShaderIncludesCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "check-shader-includes", "Check that every shipped Slang shader's includes are in a player's install, and that none reaches Valve's headers" );
		cmd.SetHandler( () => Environment.ExitCode = (int)CheckShaderIncludes.Run() );
		rootCommand.Add( cmd );
	}

	private static void AddValveLinesCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "valve-lines", "Count the lines of files with a Valve copyright header and fail unless the total matches the checked-in baseline" );
		var updateOption = new Option<bool>( "--update", "Write the current count as the baseline" );
		cmd.AddOption( updateOption );
		cmd.SetHandler( ( bool update ) => Environment.ExitCode = (int)ValveLines.Run( update ), updateOption );
		rootCommand.Add( cmd );
	}

	private static void AddShaderStatsCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "shader-stats", "Compile every shader combo with AMD's Radeon GPU Analyzer and write register use and occupancy to docs/reference/shader-stats.md" );
		var asicOption = new Option<string[]>( "--asic",
			description: "Target to analyze, repeatable. The first one gets the detailed tables",
			getDefaultValue: () => ShaderStats.DefaultAsics )
		{ AllowMultipleArgumentsPerToken = true };
		var shaderOption = new Option<string[]>( "--shader",
			description: "Only recompile these .shader files, keeping the stats already gathered for the rest",
			getDefaultValue: () => [] )
		{ AllowMultipleArgumentsPerToken = true };
		cmd.AddOption( asicOption );
		cmd.AddOption( shaderOption );
		cmd.SetHandler( ( string[] asics, string[] shaders ) =>
		{
			Environment.ExitCode = (int)new ShaderStats( asics, shaders ).Run();
		}, asicOption, shaderOption );
		rootCommand.Add( cmd );
	}

	private static void AddGenerateSolutionsCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "generate-solutions", "Generate Visual Studio solutions without building them" );
		var configOption = new Option<BuildConfiguration>( "--config",
			getDefaultValue: () => BuildConfiguration.Developer );
		var moduleOption = new Option<string>( "--module", getDefaultValue: () => null );
		var platformOption = new Option<string>( "--platform", getDefaultValue: () => null );
		cmd.AddOption( configOption );
		cmd.AddOption( moduleOption );
		cmd.AddOption( platformOption );
		cmd.SetHandler( ( BuildConfiguration config, string module, string platform ) =>
		{
			Environment.ExitCode = (int)new GenerateSolutions( config, module, platform ).Run();
		}, configOption, moduleOption, platformOption );
		rootCommand.Add( cmd );
	}

	private static void AddWriteVersionCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "write-version", "Write version information to game/.version" );
		cmd.SetHandler( () => { Environment.ExitCode = (int)new WriteVersion().Run(); } );
		rootCommand.Add( cmd );
	}

	private static void AddNvPatchCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "nvpatch", "Apply NvPatch to game executables" );
		cmd.SetHandler( () => { Environment.ExitCode = (int)new NvPatch().Run(); } );
		rootCommand.Add( cmd );
	}

	private static void AddBuildAddonsCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "build-addons", "Build addons and menu" );
		var seedOnly = new Option<bool>( "--seed-only", "Only rebuild the shipped addon DLL cache." );
		cmd.AddOption( seedOnly );
		cmd.SetHandler( ( bool onlySeeds ) => { Environment.ExitCode = (int)new BuildAddons().Run( onlySeeds ); }, seedOnly );
		rootCommand.Add( cmd );
	}

	private static void AddBuildMountCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "build-mount", "Compile mount addons into game/mounts/ " );
		var projectOption = new Option<string[]>( "--project",
			description: "Mount .sbproj(s) to build.",
			getDefaultValue: () => [] )
		{ AllowMultipleArgumentsPerToken = true };
		var outOption = new Option<string>( "--out",
			description: "Directory to put each mount's folder in. Defaults to game/mounts/",
			getDefaultValue: () => null );
		cmd.AddOption( projectOption );
		cmd.AddOption( outOption );
		cmd.SetHandler( ( string[] projects, string output ) =>
		{
			Environment.ExitCode = (int)new BuildMount( projects, output ).Run();
		}, projectOption, outOption );
		rootCommand.Add( cmd );
	}

	private static void AddSummaryCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "summary", "Write the GitHub Actions job summary from the steps run so far" );
		cmd.SetHandler( () => GitHubActions.WriteSummary() );
		rootCommand.Add( cmd );
	}

}

using System;
using System.IO;
using System.Text.Json.Nodes;

namespace Editor;

partial class StandaloneExporter
{
	// Another product's Steam app id, which an exported game never runs as (the game falls back to 480)
	internal const uint ReservedAppId = 590830;

	internal static void CheckAppId( uint appId )
	{
		if ( appId == ReservedAppId )
			throw new InvalidOperationException( $"Steam App ID {ReservedAppId} belongs to another product, so the game couldn't run as it: give your game's own App ID, or 0 for a game that isn't on Steam" );
	}

	// A shader that doesn't compile would draw nothing in the exported game, so the export stops
	void CheckShaders()
	{
		if ( PackageManifest.ShaderFailures.Count > 0 )
			throw new InvalidOperationException( $"These shaders don't compile, so the export can't carry them: {string.Join( ", ", PackageManifest.ShaderFailures )} (the editor's console says why)" );
	}

	// Sandbox.Tools ships, as upstream's exports have it: the app system's shutdown references its types.
	private static string[] ManagedBlacklist = [
		"Frtbox.Backend.Tools.dll",
		"CodeGen.dll",
		"contentworker.dll",
		"CrashReporter.dll",
		"frtbox-cli.dll",
		"frtbox-export.dll",
		"frtbox-standalone.dll",
		"frtbox-standalone-server.dll",
		"MenuBuild.dll",
		"PackageBuild.dll",
		"panelgallery.dll",
		"scenelab.dll",
		"ShaderCompiler.dll",
	];

	// The menu addon a client has, compiled here as the game's code is: its overlays always, and the pause menu, the settings and the developer console as the export was asked for (Frtbox.ExportMenu reads that back)
	async Task QueueMenu( string baseDir )
	{
		if ( _exportConfig.DedicatedServer ) return;

		var engineDir = Environment.CurrentDirectory;
		var source = Path.Combine( engineDir, Frtbox.ExportMenu.Folder );
		var target = Path.Combine( baseDir, Frtbox.ExportMenu.Folder );
		var menu = Project.AddFromFile( Path.Combine( source, ".sbproj" ) ) ?? throw new InvalidOperationException( $"Couldn't load the menu addon at {source}" );

		using var group = new CompileGroup( "ExportMenu" );
		var settings = menu.Config.GetCompileSettings();
		settings.ReleaseMode = Compiler.ReleaseMode.Release;
		// As Project compiles a standalone-only menu at run time
		settings.Unsafe = true;
		settings.Whitelist = false;
		settings.IgnoreFolders.Add( "editor" );
		settings.IgnoreFolders.Add( "unittest" );

		var compiler = group.CreateCompiler( menu.Package.CompilerName, menu.GetCodePath(), settings );
		compiler.UseAbsoluteSourcePaths = false;
		foreach ( var reference in settings.DistinctAssemblyReferences )
			compiler.AddReference( reference );
		compiler.GeneratedCode.AppendLine( "global using Microsoft.AspNetCore.Components;" );
		compiler.GeneratedCode.AppendLine( "global using Microsoft.AspNetCore.Components.Rendering;" );
		compiler.GeneratedCode.AppendLine( "global using static Sandbox.Internal.GlobalGameNamespace;" );
		compiler.GeneratedCode.AppendLine( $"[assembly: global::System.Reflection.AssemblyMetadata( \"Ident\", {menu.Config.FullIdent.QuoteSafe()} )]" );
		compiler.GeneratedCode.AppendLine( $"[assembly: global::System.Reflection.AssemblyMetadata( \"EngineVersion\", {Sandbox.Engine.Protocol.Api.ToString().QuoteSafe()} )]" );
		compiler.GeneratedCode.AppendLine( $"[assembly: global::System.Reflection.AssemblyMetadata( \"EngineMinorVersion\", {1.ToString().QuoteSafe()} )]" );

		await group.BuildAsync();
		if ( !compiler.BuildSuccess )
			throw new InvalidOperationException( $"The menu addon didn't compile:\n{group.BuildResult.BuildDiagnosticsString()}" );

		// The menu host mounts it (Sandbox.Menu/MenuDll.cs); an export keeps its notices in bin
		Directory.CreateDirectory( Path.Combine( baseDir, "thirdpartylegalnotices" ) );

		var bin = Path.Combine( target, ".bin" );
		Directory.CreateDirectory( bin );
		foreach ( var output in group.BuildResult.Output )
			await File.WriteAllBytesAsync( Path.Combine( bin, $"{output.Compiler.AssemblyName}.dll" ), output.AssemblyData );

		var config = JsonNode.Parse( await File.ReadAllTextAsync( Path.Combine( source, ".sbproj" ) ) )!.AsObject();
		var meta = config["Metadata"] as JsonObject ?? [];
		meta[Frtbox.ExportMenu.PauseMenuMeta] = _exportConfig.PauseMenu;
		meta[Frtbox.ExportMenu.DeveloperConsoleMeta] = _exportConfig.DeveloperConsole;
		config["Metadata"] = meta;
		await File.WriteAllTextAsync( Path.Combine( target, ".sbproj" ), config.ToJsonString( new() { WriteIndented = true } ) );

		foreach ( var file in Directory.EnumerateFiles( menu.GetCodePath(), "*.scss", SearchOption.AllDirectories ) )
			QueueCopy( file, Path.Combine( target, Frtbox.ExportMenu.Styles, Path.GetRelativePath( menu.GetCodePath(), file ) ), BuildStep.CopyMisc );

		var localization = Path.Combine( source, "Localization" );
		foreach ( var file in Directory.Exists( localization ) ? Directory.EnumerateFiles( localization, "*", SearchOption.AllDirectories ) : [] )
			QueueCopy( file, Path.Combine( target, "Localization", Path.GetRelativePath( localization, file ) ), BuildStep.CopyMisc );
	}

	// With these an export needs no Slang; records are named for their source's name and bytes, so they're found wherever the export is.
	private static IEnumerable<string> GetShaderCacheFiles( string engineDir, IEnumerable<string> exportedSources )
	{
		var cache = Path.Combine( engineDir, "shadercache" );
		if ( !Directory.Exists( cache ) ) return [];

		// compiler.txt names the compiler that made the records, which their keys carry, for an install without Slang
		var records = ShaderRecordsOf( Directory.EnumerateFiles( cache, "*.slangout" ), exportedSources );
		var compiler = Path.Combine( cache, "compiler.txt" );
		if ( File.Exists( compiler ) ) records.Add( compiler );
		return records;
	}

	// A record is <source file name>.<first 16 hex digits of the source's SHA-256>.slangout (SlangOutput.PathOf), the hash "none" for converted core shaders.
	internal static List<string> ShaderRecordsOf( IEnumerable<string> records, IEnumerable<string> exportedSources )
	{
		var byName = records
			.Select( record => (Record: record, Name: Path.GetFileNameWithoutExtension( record )) )
			.Select( x => (x.Record, Source: Path.GetFileNameWithoutExtension( x.Name ), Hash: Path.GetExtension( x.Name ).TrimStart( '.' )) )
			.Where( x => x.Source.Length > 0 && x.Hash.Length > 0 )
			.ToList();

		var names = byName.Select( x => x.Source ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		var exported = exportedSources
			.Where( source => names.Contains( Path.GetFileName( source ) ) && File.Exists( source ) )
			.Select( source => (Name: Path.GetFileName( source ), Hash: Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( File.ReadAllBytes( source ) ) )[..16]) )
			.ToHashSet();

		return byName
			.Where( x => x.Hash == "none" || exported.Any( e => e.Name.Equals( x.Source, StringComparison.OrdinalIgnoreCase ) && e.Hash.Equals( x.Hash, StringComparison.OrdinalIgnoreCase ) ) )
			.Select( x => x.Record )
			.ToList();
	}
}

using System;
using System.IO;

namespace Editor;

partial class StandaloneExporter
{
	private static string[] DllBlacklist = [
		// DLLs that *aren't* needed for the game to boot
		"assetsystem.dll",
		"Qt5Concurrent.dll",
		"Qt5Core.dll",
		"Qt5Gui.dll",
		"Qt5Widgets.dll",
		"steamdatagram_gamecoordinator.dll",
		"toolframework2.dll",
		"qtadvanceddocking.dll",
		"toolscenenodes.dll",
		"steamclient64.dll",
		"propertyeditor.dll",
		"OpenImageDenoise.dll",

		// The editor's Qt and its C++ runtime (engine/Native/qtglue)
		"Qt6*.dll",
		"*qtadvanceddocking*.dll",
		"libc++.dll",
		"libunwind.dll",

		// The shader compiler: an export carries its shaders compiled (GetShaderCacheFiles) and compiles none
		"slang*.dll",
		"gfx.dll",
		"frtbox_spirvopt.dll",

		// Lavapipe, the software Vulkan driver render tests use
		"vulkan_lvp.dll",

		// Only with a Steam App ID, see GetDllFiles
		"steam_api64.dll",
	];

	private IEnumerable<string> GetDllFiles( string engineDir )
	{
		var nativeDlls = GetBlacklistedFiles( DllBlacklist, Path.Combine( engineDir, "bin", "win64" ) );
		var managedDlls = GetBlacklistedFiles( ManagedBlacklist, Path.Combine( engineDir, "bin", "managed" ) );

		var files = nativeDlls.Concat( managedDlls );

		var steam = Path.Combine( engineDir, "bin", "win64", "steam_api64.dll" );
		if ( _exportConfig.AppId != 0 && File.Exists( steam ) )
			files = files.Append( steam );

		return files.Where( x => x.EndsWith( ".dll" ) );
	}

	/// <summary>
	/// The .NET runtime in bin/dotnet, which every engine build restores and every install ships.
	/// </summary>
	private static IEnumerable<string> GetRuntimeFiles( string engineDir )
	{
		var runtime = Path.Combine( engineDir, "bin", "dotnet" );
		if ( !Directory.Exists( runtime ) )
			throw new DirectoryNotFoundException( $"No .NET runtime at {runtime} - build the engine, which restores it" );

		var missing = MissingRuntimeFiles( runtime );
		if ( missing.Count > 0 )
			throw new InvalidOperationException( $"The .NET runtime at {runtime} is incomplete - build the engine, which restores it. Missing: {Summarize( missing )}" );

		return Directory.EnumerateFiles( runtime, "*", SearchOption.AllDirectories );
	}

	/// <summary>
	/// The files the runtime's restore placed in <paramref name="runtime"/> that aren't there, as the marker beside it lists them
	/// (<c>bin/.sbox-thirdparty-dotnet-runtime</c>). Without a marker, a runtime put there by hand, nothing can be checked.
	/// </summary>
	internal static List<string> MissingRuntimeFiles( string runtime )
	{
		var marker = Path.Combine( Path.GetDirectoryName( Path.TrimEndingDirectorySeparator( runtime ) ), ".sbox-thirdparty-dotnet-runtime" );
		if ( !File.Exists( marker ) )
			return [];

		const string folder = "bin/dotnet/";
		return File.ReadLines( marker ).Skip( 1 )
			.Select( line => line.Trim().Replace( '\\', '/' ) )
			.Select( line => line.IndexOf( folder, StringComparison.OrdinalIgnoreCase ) is var at and >= 0 ? line[(at + folder.Length)..] : null )
			.Where( relative => !string.IsNullOrEmpty( relative ) && !File.Exists( Path.Combine( runtime, relative ) ) )
			.ToList();
	}

	/// <summary>
	/// What an export's copy of the runtime, <paramref name="target"/>, lacks of <paramref name="source"/>: files missing or of
	/// another length. The exported executable looks for .NET in its bin/dotnet alone, so a partial copy doesn't start.
	/// </summary>
	internal static List<string> RuntimeCopyProblems( string source, string target )
	{
		var problems = new List<string>();
		foreach ( var file in Directory.EnumerateFiles( source, "*", SearchOption.AllDirectories ) )
		{
			var relative = Path.GetRelativePath( source, file );
			var copy = new FileInfo( Path.Combine( target, relative ) );
			if ( !copy.Exists )
				problems.Add( $"{relative} is missing" );
			else if ( copy.Length != new FileInfo( file ).Length )
				problems.Add( $"{relative} is {copy.Length} bytes, not {new FileInfo( file ).Length}" );
		}

		return problems;
	}

	static string Summarize( List<string> items ) => items.Count <= 5 ? string.Join( ", ", items ) : $"{string.Join( ", ", items.Take( 5 ) )} and {items.Count - 5} more";

	/// <summary>
	/// Fails the export when its bin/dotnet isn't a complete copy of the engine's runtime.
	/// </summary>
	private void ValidateExportedRuntime()
	{
		var source = Path.Combine( Environment.CurrentDirectory, "bin", "dotnet" );
		var target = Path.Combine( _exportConfig.TargetDir, "bin", "dotnet" );
		var problems = RuntimeCopyProblems( source, target );
		if ( problems.Count > 0 )
			throw new InvalidOperationException( $"The export's .NET runtime in {target} is incomplete, so the game wouldn't start: {Summarize( problems )}" );
	}

	/// <summary>
	/// Core files that aren't compiled resources but are read at runtime.
	/// </summary>
	private static string[] CoreWhitelist = [
		"debug/*",

		// Loaded as an image by WaterOverlay
		"textures/water/splashwake1.png",

		// Interface
		"fonts/*.ttf",
		"styles/**/*",
		"ui/**/*",

		// Config files
		"cfg/*",

		// Shader sources: a compiled shader is only current while its sources and includes are there to hash, and the
		// engine recompiles a stale one from them
		"shaders/**/*.shader",
		"shaders/**/*.slang",
		"shaders/**/*.slangh",
		"shaders/**/*.hlsl",
		"shaders/**/*.fxc",
		"shaders/**/*.h",
	];

	/// <summary>
	/// Core folders only the editor uses.
	/// </summary>
	private static readonly string[] CoreEditorFolders = ["tools", "templates", "maps"];

	/// <summary>
	/// Every core file apart from the editor's: resources load from their sources (README: nothing reads compiled
	/// files), and the engine loads plenty of core resources by name - error assets, lighting lookups, physics surfaces,
	/// default effects and sounds - so nothing references them as assets.
	/// </summary>
	private IEnumerable<string> GetCoreFiles( string engineDir )
	{
		var core = Path.Combine( engineDir, "core" );

		return Directory.EnumerateFiles( core, "*", SearchOption.AllDirectories )
			.Where( x => !CoreEditorFolders.Contains( Path.GetRelativePath( core, x ).Split( Path.DirectorySeparatorChar )[0], StringComparer.OrdinalIgnoreCase ) )
			.Where( x => !x.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) )
			.Where( x => !IsSavedSetting( Path.GetRelativePath( core, x ).Replace( '\\', '/' ) ) )
			.ToList();
	}

	/// <summary>
	/// The key bindings and console variables the engine saved for whoever is exporting: theirs, not the game's.
	/// </summary>
	static bool IsSavedSetting( string coreFile ) =>
		coreFile.Equals( "cfg/machine_convars.json", StringComparison.OrdinalIgnoreCase )
		|| (coreFile.StartsWith( "cfg/user_keys_", StringComparison.OrdinalIgnoreCase ) && coreFile.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ));

	/// <summary>
	/// Resources outside core referenced by core surfaces, such as impact sounds, decals and prefabs.
	/// </summary>
	private static IEnumerable<CodeResource> GetCoreSurfaceReferences( string engineDir, IEnumerable<string> coreFiles )
	{
		var core = Path.GetFullPath( Path.Combine( engineDir, "core" ) ) + Path.DirectorySeparatorChar;

		foreach ( var path in coreFiles.Where( x => x.EndsWith( ".surface", StringComparison.OrdinalIgnoreCase ) ) ) // f&rtbox: the surfaces' sources, there being no compiled ones
		{
			var asset = AssetSystem.FindByPath( path );
			if ( asset is null )
			{
				Logger.Warning( $"Couldn't find {path}, it and its references won't be exported" );
				continue;
			}

			foreach ( var reference in asset.GetReferences( true ).Prepend( asset ) )
			{
				var relativePath = reference.GetCompiledFile( false )?.TrimStart( '/', '\\' );
				var absolutePath = reference.GetCompiledFile( true );

				if ( string.IsNullOrEmpty( relativePath ) || string.IsNullOrEmpty( absolutePath ) )
					continue;

				if ( Path.GetFullPath( absolutePath ).StartsWith( core, StringComparison.OrdinalIgnoreCase ) )
					continue;

				yield return new CodeResource( relativePath, absolutePath );
			}
		}
	}

	private static IEnumerable<string> GetBlacklistedFiles( string[] blacklist, string absoluteDirectory )
	{
		var allFiles = new List<string>();

		foreach ( var file in Directory.GetFiles( absoluteDirectory ) )
		{
			var fileName = Path.GetFileName( file );

			if ( blacklist != null )
				if ( blacklist.Any( x => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression( x, fileName ) ) )
					continue;

			allFiles.Add( file );
		}

		return allFiles;
	}

	private IEnumerable<string> GetWhitelistedFiles( string[] whitelist, string absoluteDirectory )
	{
		var allFiles = new List<string>();
		foreach ( var entry in whitelist )
		{
			var normalizedEntry = entry.Replace( '/', Path.DirectorySeparatorChar );

			if ( entry.Contains( "**" ) )
			{
				// Handle recursive directory patterns
				var parts = normalizedEntry.Split( new[] { "**" }, 2, StringSplitOptions.RemoveEmptyEntries );
				var baseDirectory = parts[0].TrimEnd( Path.DirectorySeparatorChar );
				var filePattern = parts[1].TrimStart( Path.DirectorySeparatorChar );

				var fullPath = Path.Combine( absoluteDirectory, baseDirectory );
				try
				{
					if ( Directory.Exists( fullPath ) )
					{
						allFiles.AddRange( Directory.GetFiles( fullPath, filePattern, SearchOption.AllDirectories ) );
					}
					else
					{
						Log.Warning( $"Directory not found: {fullPath}" );
					}
				}
				catch ( DirectoryNotFoundException )
				{
					Log.Warning( $"{entry} doesn't exist" );
				}
			}
			else
			{
				// Handle non-recursive patterns
				var directory = Path.GetDirectoryName( normalizedEntry ) ?? ".";
				var filePattern = Path.GetFileName( normalizedEntry );

				var fullPath = Path.Combine( absoluteDirectory, directory );
				try
				{
					if ( Directory.Exists( fullPath ) )
					{
						allFiles.AddRange( Directory.GetFiles( fullPath, filePattern, SearchOption.TopDirectoryOnly ) );
					}
					else
					{
						Logger.Warning( $"Directory not found: {fullPath}" );
					}
				}
				catch ( DirectoryNotFoundException )
				{
					Logger.Warning( $"{entry} doesn't exist" );
				}
			}
		}

		return allFiles;
	}
}

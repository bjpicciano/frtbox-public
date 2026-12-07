using System.Text.Json.Nodes;
using static Facepunch.Constants;

namespace Facepunch.Frtbox;

internal static class LinuxServer
{
	const string Rid = "linux-x64";
	const string NativeFolder = "linuxsteamrt64";
	const string Launcher = "SboxServer/Sbox-Server.csproj";

	public static ExitCode Run( string output ) => BuildDisplay.Run( "Linux dedicated server", () => Steps.Build.WritingByName( "Linux dedicated server", () =>
	{
		var root = Directory.GetCurrentDirectory();
		var game = Path.Combine( root, "game" );
		if ( !File.Exists( Path.Combine( game, "bin", "managed", "Sandbox.Engine.dll" ) ) )
		{
			Log.Error( "game/bin/managed has no engine: build first (SboxBuild build)" );
			return ExitCode.Failure;
		}

		var temp = Path.Combine( Path.GetTempPath(), $"frtbox-linux-server-{Guid.NewGuid():N}" );
		try
		{
			BuildDisplay.Status( "Native libraries for Linux" );
			if ( !NativeLibraries( root, game ) ) return ExitCode.Failure;

			BuildDisplay.Status( $"Publish the {Rid} server launcher" );
			if ( !PublishLauncher( root, game, temp ) ) return ExitCode.Failure;

			BuildDisplay.Status( $"Stage the .NET runtime for {Rid}" );
			if ( !StageRuntime( game, temp ) ) return ExitCode.Failure;

			if ( output is not null )
			{
				BuildDisplay.Status( $"Copy the server to {output}" );
				CopyServer( game, Path.GetFullPath( output ) );
				// The checkout keeps LICENSE.md above game/, so a copy of game/ alone would leave the engine's licence behind
				File.Copy( Path.Combine( root, "LICENSE.md" ), Path.Combine( Path.GetFullPath( output ), "LICENSE.md" ), true );
			}

			Log.Info( $"Linux dedicated server: {(output is null ? "game/frtbox-server" : Path.Combine( output, "frtbox-server" ))}" );
			return ExitCode.Success;
		}
		finally
		{
			try { if ( Directory.Exists( temp ) ) Directory.Delete( temp, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
		}
	} ) );

	static bool NativeLibraries( string root, string game )
	{
		var python = OperatingSystem.IsWindows() ? "python" : "python3";
		var native = Path.Combine( game, "bin", NativeFolder );
		if ( !Utility.RunProcess( python, $"-I engine/Tools/NativeDeps/nativedeps.py fetch box3d box2d assetlib ufbx meshoptimizer --target linux --stage \"{native}\"", root, timeoutMs: 30 * 60 * 1000 ) )
		{
			Log.Error( "nativedeps.py couldn't build the Linux libraries (see above)" );
			return false;
		}

		if ( !Utility.RunProcess( python, $"-I engine/Frtbox.Backend.Steam/fetch_deps.py --rid {Rid} --install \"{game}\"", root, timeoutMs: 10 * 60 * 1000 ) )
		{
			Log.Error( "fetch_deps.py couldn't fetch the Steamworks redistributable for Linux (see above)" );
			return false;
		}

		// What the engine's NuGet packages carry for Linux: the launchers have no deps.json to find them in runtimes/
		var packaged = Path.Combine( game, "bin", "managed", "runtimes", Rid, "native" );
		if ( Directory.Exists( packaged ) )
		{
			foreach ( var file in Directory.EnumerateFiles( packaged ) )
				GameFileLinks.CopyReplacing( file, Path.Combine( native, Path.GetFileName( file ) ) );
		}
		return true;
	}

	static bool PublishLauncher( string root, string game, string temp )
	{
		// frtbox-server is NuGet's apphost for linux-x64, at the version deps.json pins (engine/Launcher/Directory.Build.targets)
		if ( Pin( "dotnet-apphost" ) is not var (hostVersion, hostHash) ) return false;

		var launcherDir = Path.Combine( root, "engine", "Launcher" );
		var output = Path.Combine( temp, "launcher" );
		// Its own obj folder: in the Windows publish's, MSBuild's incremental clean would delete game/frtbox-server.exe
		var properties = $"-p:SelfContained=false -p:AppHostRelativeDotNet=bin/dotnet -p:LauncherIntermediateSuffix=-{Rid} -p:FrtboxAppHostPackVersion={hostVersion}";
		if ( !Utility.RunDotnetCommand( launcherDir, $"restore {Launcher} -r {Rid} -p:Configuration=Release -p:RestoreRecursive=false {properties}" ) )
			return false;

		var assets = JsonNode.Parse( File.ReadAllText( Path.Combine( root, "engine", "bin", "obj", "Release", $"{Path.GetFileNameWithoutExtension( Launcher )}-{Rid}", "project.assets.json" ) ) );
		var packages = assets?["packageFolders"]?.AsObject().Select( x => x.Key ).FirstOrDefault();
		var hostId = $"microsoft.netcore.app.host.{Rid}";
		if ( packages is null || !IsPinned( "apphost pack", Path.Combine( packages, hostId, hostVersion, $"{hostId}.{hostVersion}.nupkg" ), hostHash ) ) return false;
		if ( !Utility.RunDotnetCommand( launcherDir, $"publish {Launcher} -c Release -r {Rid} -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:BuildProjectReferences=false {properties} --no-restore -o \"{output}\"" ) )
			return false;

		Launchers.Place( root, Path.Combine( output, "frtbox-server" ), Path.Combine( game, "frtbox-server" ) );
		foreach ( var stale in new[] { "frtbox-server.dll", "frtbox-server.runtimeconfig.json" } )
		{
			var path = Path.Combine( game, stale );
			if ( File.Exists( path ) ) File.Delete( path );
		}
		return true;
	}

	static (string Version, string Sha256)? Pin( string name )
	{
		var pin = JsonNode.Parse( File.ReadAllText( Path.Combine( "engine", "Tools", "NativeDeps", "deps.json" ) ) )?["toolchains"]?[name];
		if ( pin?["version"]?.GetValue<string>() is { } version && pin[Rid]?["sha256"]?.GetValue<string>() is { } sha256 ) return (version, sha256);
		Log.Error( $"engine/Tools/NativeDeps/deps.json pins no {name} for {Rid}" );
		return null;
	}

	static bool IsPinned( string what, string package, string sha256 )
	{
		var hash = File.Exists( package ) ? Convert.ToHexStringLower( System.Security.Cryptography.SHA256.HashData( File.ReadAllBytes( package ) ) ) : null;
		if ( hash == sha256 ) return true;
		Log.Error( $"The {what} {package} isn't the one deps.json pins (sha256 {hash ?? "missing"}, pinned {sha256})" );
		return false;
	}

	static bool StageRuntime( string game, string temp )
	{
		if ( Pin( "dotnet-runtime" ) is not var (pinned, pinnedHash) ) return false;

		var probe = Path.Combine( temp, "runtime-probe" );
		var published = Path.Combine( temp, "runtime" );
		Directory.CreateDirectory( probe );
		File.WriteAllText( Path.Combine( probe, "runtimeprobe.csproj" ), $"""
			<Project Sdk="Microsoft.NET.Sdk">
				<PropertyGroup>
					<OutputType>Exe</OutputType>
					<TargetFramework>net10.0</TargetFramework>
					<RuntimeIdentifier>{Rid}</RuntimeIdentifier>
					<SelfContained>true</SelfContained>
					<RuntimeFrameworkVersion>{pinned}</RuntimeFrameworkVersion>
					<SatelliteResourceLanguages>en</SatelliteResourceLanguages>
					<GenerateDocumentationFile>false</GenerateDocumentationFile>
				</PropertyGroup>
				<!-- The framework's own manifest, which a self-contained publish leaves out and hostfxr needs to take the folder for a framework -->
				<Target Name="FrameworkManifest" AfterTargets="Publish">
					<ItemGroup>
						<_Pack Include="@(ResolvedRuntimePack)" Condition="'%(ResolvedRuntimePack.FrameworkName)' == 'Microsoft.NETCore.App'" />
					</ItemGroup>
					<Copy SourceFiles="%(_Pack.PackageDirectory)/runtimes/$(RuntimeIdentifier)/lib/$(TargetFramework)/Microsoft.NETCore.App.deps.json" DestinationFolder="$(PublishDir)framework" />
					<WriteLinesToFile File="$(PublishDir)framework/package.txt" Lines="%(_Pack.PackageDirectory)" Overwrite="true" />
				</Target>
			</Project>
			""" );
		File.WriteAllText( Path.Combine( probe, "Program.cs" ), "static class Program { static void Main() { } }\n" );
		if ( !Utility.RunDotnetCommand( probe, $"publish runtimeprobe.csproj -c Release -o \"{published}\"" ) )
			return false;

		var config = JsonNode.Parse( File.ReadAllText( Path.Combine( published, "runtimeprobe.runtimeconfig.json" ) ) );
		var version = config?["runtimeOptions"]?["includedFrameworks"]?[0]?["version"]?.GetValue<string>();
		if ( version is null )
		{
			Log.Error( "The runtime probe's runtimeconfig.json names no included framework" );
			return false;
		}

		if ( version != pinned )
		{
			Log.Error( $"The runtime probe has .NET {version}, not the {pinned} deps.json pins" );
			return false;
		}

		var packageFolder = File.ReadAllText( Path.Combine( published, "framework", "package.txt" ) ).Trim();
		if ( !IsPinned( "runtime pack", Path.Combine( packageFolder, $"microsoft.netcore.app.runtime.{Rid}.{pinned}.nupkg" ), pinnedHash ) ) return false;

		var icu = Path.Combine( AppContext.BaseDirectory, "icu", Rid );
		if ( !Directory.Exists( icu ) || Directory.GetFiles( icu, "libicuuc.so.*" ).Length == 0 )
		{
			Log.Error( $"No app-local ICU in {icu}: restore and rebuild SboxBuild" );
			return false;
		}

		var dotnet = Path.Combine( game, "bin", "dotnet" );
		if ( Directory.Exists( dotnet ) ) Directory.Delete( dotnet, true );
		var framework = Path.Combine( dotnet, "shared", "Microsoft.NETCore.App", version );
		var fxr = Path.Combine( dotnet, "host", "fxr", version );
		Directory.CreateDirectory( framework );
		Directory.CreateDirectory( fxr );
		foreach ( var file in Directory.EnumerateFiles( published ) )
		{
			var name = Path.GetFileName( file );
			if ( name.StartsWith( "runtimeprobe", StringComparison.Ordinal ) ) continue;
			File.Copy( file, Path.Combine( name == "libhostfxr.so" ? fxr : framework, name ), true );
		}
		foreach ( var file in Directory.EnumerateFiles( icu ) )
			File.Copy( file, Path.Combine( framework, Path.GetFileName( file ) ), true );

		var manifest = Path.Combine( published, "framework", "Microsoft.NETCore.App.deps.json" );
		if ( !File.Exists( manifest ) )
		{
			Log.Error( $"The runtime pack's Microsoft.NETCore.App.deps.json wasn't copied to {manifest}" );
			return false;
		}
		File.Copy( manifest, Path.Combine( framework, Path.GetFileName( manifest ) ), true );

		Log.Info( $".NET {version} for {Rid} in game/bin/dotnet" );
		return true;
	}

	static void CopyServer( string game, string output )
	{
		static bool WindowsOnly( string relative )
		{
			var path = relative.Replace( '\\', '/' );
			var name = Path.GetFileName( path );
			return path.StartsWith( "bin/win64", StringComparison.OrdinalIgnoreCase ) || path.StartsWith( "_redist/", StringComparison.OrdinalIgnoreCase )
				|| path.StartsWith( "logs/", StringComparison.OrdinalIgnoreCase )
				|| path.StartsWith( "bin/managed/runtimes/win", StringComparison.OrdinalIgnoreCase ) || path.StartsWith( "bin/managed/runtimes/osx", StringComparison.OrdinalIgnoreCase )
				|| name.EndsWith( ".exe", StringComparison.OrdinalIgnoreCase )
				|| (!path.Contains( '/' ) && name.EndsWith( ".dll", StringComparison.OrdinalIgnoreCase ));
		}

		if ( Directory.Exists( output ) ) Directory.Delete( output, true );
		foreach ( var file in Directory.EnumerateFiles( game, "*", SearchOption.AllDirectories ) )
		{
			var relative = Path.GetRelativePath( game, file );
			if ( WindowsOnly( relative ) ) continue;
			var target = Path.Combine( output, relative );
			Directory.CreateDirectory( Path.GetDirectoryName( target ) );
			File.Copy( file, target );
		}
	}
}

using Editor;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace StandaloneTests;

/// <summary>
/// Tests for the Standalone export pipeline
/// </summary>
[TestClass]
public class StandaloneTest
{
	[TestInitialize]
	public void TestInitialize()
	{
		Project.Clear();
	}

	[TestCleanup]
	public void TestCleanup()
	{
		Project.Clear();
	}

	// Slow: full export plus booting a second engine. PR runs skip it, master runs it.
	[TestMethod]
	[TestCategory( "Slow" )]
	public async Task ExportAndRun()
	{
		Missing.Windows( "a standalone export is the launcher's Windows apphost with the game in its PE resources" );

		var config = new ExportConfig();
		var tempFolderName = Guid.NewGuid().ToString();
		config.TargetDir = Path.Combine( Path.GetTempPath(), tempFolderName, "sboxexportest" );
		config.AppId = 480; // SpaceWar AppID
		/* f&rtbox: upstream's icon is Facepunch's and not in the repository */
		config.TargetIcon = ExportContents.WriteIcon( Path.Combine( Path.GetTempPath(), tempFolderName ) ); // the wizard always offers one, so exercise the icon path

		// We'll test to make sure this env var isn't changed by running the exported game
		// f&rtbox: the launcher's variable is FRTBOX_ENGINE
		var oldEnginePath = Environment.GetEnvironmentVariable( "FRTBOX_ENGINE", EnvironmentVariableTarget.User );
		var newEnginePath = oldEnginePath;

		try
		{
			var project = Project.AddFromFile( "unittest/addons/spacewars/.sbproj" );
			config.Project = project;
			config.ExecutableName = project.Package.Ident;

			CleanOutput( config );

			//
			// Build the project
			//
			{
				var exporter = await StandaloneExporter.FromConfig( config );
				await exporter.Run();
			}

			//
			// The game is the standalone launcher's apphost with the game's identity in its PE
			// resources; the launcher assembly lives in bin/managed with the rest of the engine.
			// Nothing about the game's identity is a loose file in assets/.
			//
			{
				var executable = Path.Combine( config.TargetDir, $"{config.ExecutableName}.exe" );
				Assert.IsTrue( File.Exists( executable ), "Export is missing its executable" );

				foreach ( var file in new[] { "frtbox-standalone.dll", "frtbox-standalone.runtimeconfig.json" } )
				{
					Assert.IsTrue( File.Exists( Path.Combine( config.TargetDir, "bin", "managed", file ) ), $"Export is missing bin/managed/{file}" );
				}

				// The engine's .NET runtime, which the executable looks for first, all of it
				var runtime = Path.Combine( Environment.CurrentDirectory, "bin", "dotnet" );
				foreach ( var file in Directory.EnumerateFiles( runtime, "*", SearchOption.AllDirectories ) )
				{
					var relative = Path.GetRelativePath( runtime, file );
					Assert.IsTrue( File.Exists( Path.Combine( config.TargetDir, "bin", "dotnet", relative ) ), $"Export is missing bin/dotnet/{relative}" );
				}

				Assert.AreEqual( 1, Directory.GetFiles( config.TargetDir ).Length, $"Only the executable should sit in the export root, found: {string.Join( ", ", Directory.GetFiles( config.TargetDir ).Select( Path.GetFileName ) )}" );

				var assets = Path.Combine( config.TargetDir, Standalone.GamePath );
				Assert.IsFalse( File.Exists( Path.Combine( assets, ".sbproj" ) ), "Export shouldn't have a loose .sbproj" );
				Assert.IsFalse( File.Exists( Path.Combine( assets, "standalone.manifest.json" ) ), "Export shouldn't have a loose manifest" );

				// Only compiled assemblies ship - never the code archive (the game's source) or doc xml
				var binFiles = Directory.GetFiles( Path.Combine( assets, ".bin" ) ).Select( Path.GetFileName ).ToArray();
				Assert.IsTrue( binFiles.Length > 0, ".bin should contain the game's assemblies" );
				CollectionAssert.AreEquivalent( binFiles.Where( f => f.EndsWith( ".dll" ) ).ToArray(), binFiles, $".bin should only contain assemblies, has: {string.Join( ", ", binFiles )}" );

				// What Windows shows for the exe (Explorer, Defender, SmartScreen) is the game, not the template it was made from
				var versionInfo = FileVersionInfo.GetVersionInfo( executable );
				Assert.AreEqual( project.Config.Title, versionInfo.ProductName, "Executable's version info should name the game" );
				Assert.AreEqual( project.Config.Title, versionInfo.FileDescription, "Executable's version info should name the game" );
				Assert.IsFalse( (versionInfo.OriginalFilename ?? "").Contains( "frtbox-standalone" ), "Executable still carries the template's version info" );

				// Resource names are UTF-16 in the PE resource directory, RCDATA contents are our UTF-8 JSON
				var image = File.ReadAllBytes( executable );
				foreach ( var resource in new[] { Standalone.ManifestResourceName, Standalone.ProjectConfigResourceName } )
				{
					Assert.IsTrue( image.AsSpan().IndexOf( System.Text.Encoding.Unicode.GetBytes( resource ) ) >= 0, $"Executable has no {resource} resource" );
				}
				Assert.IsTrue( image.AsSpan().IndexOf( System.Text.Encoding.UTF8.GetBytes( $"\"Ident\":\"{project.Config.Ident}\"" ) ) >= 0, "Executable's manifest doesn't name the game" );

				// Nothing references surfaces as assets, without them every MeshComponent fails to build
				Assert.IsTrue( File.Exists( Path.Combine( config.TargetDir, "core", "surfaces", "default.surface" ) ), "Export is missing core/surfaces/default.surface" );

				// f&rtbox: what an export of ours holds beyond this
				ExportContents.Check( config.TargetDir );
			}

			//
			// Run the exported project, make sure it launches and exits cleanly
			//
			{
				// f&rtbox: run from another folder with the checkout out of its environment, so it can only load what it carries
				var moved = ExportedGame.MoveAway( config.TargetDir, Path.Combine( Path.GetTempPath(), tempFolderName ) );
				var run = await ExportedGame.Run( moved, config.ExecutableName, ["-headless", "-test-standalone"], TimeSpan.FromMinutes( 5 ) );
				Assert.AreEqual( 0, run.ExitCode, $"Process exited with code {run.ExitCode}:\n{run.Tail}" );
				ExportedGame.AssertSelfContained( run, moved );
				Assert.IsFalse( Directory.Exists( Path.Combine( moved, ".source2", "resourceguids" ) ), "The export parsed .meta files its bake should have answered" ); // f&rtbox: a .meta parsed rather than answered by the bake (imported/resourceguids.bin) is indexed there
			}
		}
		finally
		{
			CleanOutput( config );

			newEnginePath = Environment.GetEnvironmentVariable( "FRTBOX_ENGINE", EnvironmentVariableTarget.User );

			if ( oldEnginePath != newEnginePath )
			{
				// Put it back so other tests still work
				Environment.SetEnvironmentVariable( "FRTBOX_ENGINE", oldEnginePath, EnvironmentVariableTarget.User );
			}
		}

		Assert.AreEqual( oldEnginePath, newEnginePath, "The standalone exe overwrote the user-level FRTBOX_ENGINE" );
	}

	private void CleanOutput( ExportConfig config )
	{
		if ( config?.TargetDir is null || !Directory.Exists( config.TargetDir ) )
			return;

		try
		{
			Directory.Delete( config.TargetDir, true );
		}
		catch ( IOException )
		{
			Thread.Sleep( 500 );
			Directory.Delete( config.TargetDir, true );
		}
		catch ( UnauthorizedAccessException )
		{
			Thread.Sleep( 500 );
			Directory.Delete( config.TargetDir, true );
		}
	}

}

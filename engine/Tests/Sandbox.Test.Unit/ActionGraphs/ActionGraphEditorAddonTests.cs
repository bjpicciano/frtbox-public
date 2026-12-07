using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ActionGraphTests;

// Every project's editor code references these two, which use our ActionGraph stand-in: if either stops compiling, so does that code
[TestClass]
[DoNotParallelize]
public class ActionGraphEditorAddonTests
{
	private static readonly string[] ToolReferences =
	[
		"Sandbox.Tools", "Sandbox.Compiling", "System.Diagnostics.Process", "System.Net.WebSockets",
		"System.Net.WebSockets.Client", "Microsoft.Win32.Registry", "System.Memory", "Sandbox.Bind",
		"Facepunch.ActionGraphs", "SkiaSharp", "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp"
	];

	private static string GameFolder()
	{
		var dir = new DirectoryInfo( Directory.GetCurrentDirectory() );
		while ( dir is not null && !Directory.Exists( Path.Combine( dir.FullName, "game", "editor", "ActionGraph" ) ) ) dir = dir.Parent;
		Assert.IsNotNull( dir, "Couldn't find the repository's game folder" );
		return Path.Combine( dir.FullName, "game" );
	}

	private static Compiler CreateToolCompiler( CompileGroup group, string name, string projectFolder )
	{
		var project = JsonNode.Parse( File.ReadAllText( Directory.GetFiles( projectFolder, "*.sbproj" ).Single() ) );
		var settings = project?["Metadata"]?["Compiler"] is { } compiler
			? compiler.Deserialize<Compiler.Configuration>( new JsonSerializerOptions { PropertyNameCaseInsensitive = true } )
			: new Compiler.Configuration();

		settings.Clean();
		settings.Unsafe = true;
		settings.Whitelist = false;

		var result = group.CreateCompiler( name, Path.Combine( projectFolder, "Code" ), settings );
		result.GeneratedCode.AppendLine( "global using Microsoft.AspNetCore.Components;" );
		result.GeneratedCode.AppendLine( "global using Microsoft.AspNetCore.Components.Rendering;" );
		result.GeneratedCode.AppendLine( "global using static Sandbox.Internal.GlobalGameNamespace;" );
		result.GeneratedCode.AppendLine( "global using static Sandbox.Internal.GlobalToolsNamespace;" );

		foreach ( var reference in ToolReferences.Concat( settings.DistinctAssemblyReferences ) )
		{
			result.AddReference( reference );
		}

		return result;
	}

	private static string[] TypeNames( byte[] assembly )
	{
		using var pe = new PEReader( new MemoryStream( assembly ) );
		var metadata = pe.GetMetadataReader();
		return metadata.TypeDefinitions.Select( x => metadata.GetString( metadata.GetTypeDefinition( x ).Name ) ).ToArray();
	}

	[TestMethod]
	public async Task EditorAddonsCompile()
	{
		var game = GameFolder();

		using var group = new CompileGroup( "ActionGraphEditor" );
#pragma warning disable CA2000 // The group owns its compilers and disposes them.
		var toolbase = CreateToolCompiler( group, "toolbase", Path.Combine( game, "addons", "tools" ) );
		var actionGraph = CreateToolCompiler( group, "local.actiongraph", Path.Combine( game, "editor", "ActionGraph" ) );
#pragma warning restore CA2000
		actionGraph.AddReference( toolbase );

		await group.BuildAsync();

		Assert.IsTrue( group.BuildResult.Success, group.BuildResult.BuildDiagnosticsString() );

		var types = TypeNames( group.BuildResult.Output.Single( x => x.Compiler == actionGraph ).AssemblyData );

		CollectionAssert.IsSubsetOf( new[] { "TypeControlWidget", "EitherControlWidget", "InputActionControlWidget" }, types );
		CollectionAssert.DoesNotContain( types, "ActionGraphView" );
	}
}

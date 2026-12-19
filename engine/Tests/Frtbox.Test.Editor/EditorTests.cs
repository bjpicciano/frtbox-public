using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frtbox.Test.Editor;

[TestClass]
public class EditorTests
{
	public TestContext TestContext { get; set; } = null!;

	// An ampersand and spaces in the folder reach command lines, JSON, Qt and the compiler.
	internal static ProjectCopy CopyTemplate( string template, string ident, Action<string> log )
	{
		var copy = LocalProjects.WorkingCopy( Path.Combine( EditorSession.Game, "templates", template ), log, Path.Combine( "s&box projects", "frtbox test" ) );
		var placeholder = Path.Combine( copy.Path, "$ident.sbproj" );
		File.WriteAllText( Path.Combine( copy.Path, $"{ident}.sbproj" ), File.ReadAllText( placeholder ).Replace( $"\"Ident\": \"{template}\"", $"\"Ident\": \"{ident}\"" ) );
		File.Delete( placeholder );
		return copy;
	}

	[TestMethod]
	[TestCategory( "HardRule" )]
	[Timeout( 20 * 60 * 1000 )]
	public void TemplateOpensEditsSavesPlaysStopsPreviewsAShaderGraphAndBakesAProbe()
	{
		EditorSession.RequireBuilt();
		using var copy = CopyTemplate( "game.minimal", "frtboxtest", TestContext.WriteLine );
		var sceneFile = Path.Combine( copy.Path, "Assets", "scenes", "minimal.scene" );
		// A scene of the last session that isn't valid JSON is left closed, not the end of the editor
		File.WriteAllText( Path.Combine( copy.Path, "Assets", "scenes", "broken.scene" ), "{ not a scene" );
		Directory.CreateDirectory( Path.Combine( copy.Path, ".sbox" ) );
		File.WriteAllText( Path.Combine( copy.Path, ".sbox", "project.json" ), """{ "editor.openscenes": { "Value": "[\"scenes/broken.scene\",\"scenes/minimal.scene\"]", "Timeout": -1 }, "editor.activescene": { "Value": "\"scenes/minimal.scene\"", "Timeout": -1 } }""" );
		File.Copy( Path.Combine( EditorSession.Game, "templates", "default.shdrgrph" ), Path.Combine( copy.Path, "Assets", "preview.shdrgrph" ) );
		using var game = PrivateGameFolder.Of( EditorSession.Game );
		using var decoys = CompiledFileDecoys.Around( copy.Path, game.Path );

		using ( var editor = new EditorSession( copy.ProjectFile, TimeSpan.FromMinutes( 8 ), game.Path ) )
		{
			var status = JsonNode.Parse( editor.Mcp.Run( Scripts.Status ) )!;
			TestContext.WriteLine( $"status: {status.ToJsonString()}" );
			Assert.AreEqual( "local.frtboxtest", status["project"]?.GetValue<string>() );
			Assert.IsTrue( status["mainWindow"]!.GetValue<bool>() && status["visible"]!.GetValue<bool>(), "no main window shown" );
			Assert.AreEqual( "scenes/minimal.scene", status["scene"]?.GetValue<string>() );
			StringAssert.Contains( editor.Tail( int.MaxValue ), "Couldn't open scenes/broken.scene" );

			var edit = JsonNode.Parse( editor.Mcp.Run( Scripts.EditAndSave ) )!;
			Assert.IsTrue( edit["edited"]!.GetValue<bool>() && edit["saved"]!.GetValue<bool>(), $"edit: {edit.ToJsonString()}" );
			var saved = JsonNode.Parse( File.ReadAllText( sceneFile ) )!;
			var crate = saved["GameObjects"]!.AsArray().Single( x => x!["Name"]?.GetValue<string>() == "Crate" )!;
			CollectionAssert.AreEquivalent( new[] { "Sandbox.ModelRenderer", "Sandbox.BoxCollider", "Sandbox.SpawnPoint" }, crate["Components"]!.AsArray().Select( x => x!["__type"]!.GetValue<string>() ).ToArray() );
			Assert.AreEqual( "12,34,56", crate["Components"]!.AsArray().Single( x => x!["__type"]!.GetValue<string>() == "Sandbox.BoxCollider" )!["Scale"]!.GetValue<string>() );

			var play = JsonNode.Parse( editor.Mcp.Run( Scripts.PlayAndStop, TimeSpan.FromMinutes( 5 ) ) )!;
			TestContext.WriteLine( $"play: {play.ToJsonString()}" );
			Assert.IsTrue( play["playing"]!.GetValue<bool>() && play["objects"]!.GetValue<int>() > 0, $"the game didn't play its scene: {play.ToJsonString()}" );
			Assert.IsTrue( play["console"]!.GetValue<bool>(), $"F2 didn't open and close the console in the game the editor plays: {play.ToJsonString()}" );
			Assert.IsTrue( play["stopped"]!.GetValue<bool>() && play["sameFile"]!.GetValue<bool>(), $"stop didn't return to the scene as saved: {play.ToJsonString()}" );

			var preview = JsonNode.Parse( editor.Mcp.Run( Scripts.ShaderGraphPreview, TimeSpan.FromMinutes( 8 ) ) )!;
			TestContext.WriteLine( $"shader graph preview: {preview.ToJsonString()}" );
			Assert.IsTrue( preview["open"]!.GetValue<bool>(), $"Shader Graph didn't open the graph in a tab: {preview.ToJsonString()}" );
			Assert.IsTrue( preview["drawn"]!.GetValue<bool>(), $"Shader Graph's preview drew nothing once the graph compiled: {preview.ToJsonString()}" );
			Assert.IsTrue( preview["red"]!.GetValue<bool>(), $"Shader Graph's preview didn't follow an edit: {preview.ToJsonString()}" );
			Assert.IsTrue( preview["textured"]!.GetValue<bool>(), $"Shader Graph's preview didn't show a texture sampler's image: {preview.ToJsonString()}" );

			// Saved as a source texture, loaded back from it
			var bake = JsonNode.Parse( editor.Mcp.Run( Scripts.BakeProbe, TimeSpan.FromMinutes( 3 ) ) )!;
			TestContext.WriteLine( $"bake: {bake.ToJsonString()}" );
			Assert.IsTrue( bake["error"]?.GetValue<bool>() == false && bake["cube"]?.GetValue<bool>() == true && bake["width"]?.GetValue<int>() == bake["size"]!.GetValue<int>(), $"the baked probe didn't load back: {bake.ToJsonString()}" );
			var baked = Path.Combine( copy.Path, "Assets", bake["path"]!.GetValue<string>() );
			Assert.IsTrue( File.Exists( baked ) && File.Exists( Path.ChangeExtension( baked, ".dds" ) ), $"no {baked} and its image" );
			var sceneData = Path.Combine( copy.Path, "Assets", "scenes", "minimal_scene_data" );
			CollectionAssert.AreEqual( Array.Empty<string>(), Directory.GetFiles( sceneData, "*_c", SearchOption.AllDirectories ), "a bake wrote a compiled file" );

			Assert.AreEqual( 0, editor.Quit( TimeSpan.FromMinutes( 2 ) ), $"exit code\n{editor.Tail( 40 )}" );
		}

		Assert.IsTrue( decoys.Watched.Count >= 5, $"decoys: {string.Join( ", ", decoys.Watched )}" );
		Assert.AreEqual( 0, decoys.Opened.Count, $"compiled files opened:\n{string.Join( "\n", decoys.Opened )}" );
	}
}

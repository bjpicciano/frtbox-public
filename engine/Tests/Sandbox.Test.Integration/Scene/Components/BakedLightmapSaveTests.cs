#pragma warning disable CS0618 // The editor session's obsolete members are part of what it implements

using System;
using System.Collections.Generic;
using System.IO;
using Sandbox.Tasks;

namespace SceneTests.Components;

[TestClass]
public class BakedLightmapSaveTests
{
	/// <summary>
	/// A lightmap baked in a saved scene is written beside it as source textures, strengths and direction in the BC7 the bake
	/// asks for and indices exact, and the scene loaded again is lit from them.
	/// </summary>
	[TestMethod]
	public void ABakeIsSavedAsSourceAndLightsTheSceneLoadedAgain() => AsyncPump.RunSynchronously( async () =>
	{
		TestGraphics.Require();
		var project = Directory.CreateTempSubdirectory( "frtbox-lightmap-" ).FullName;
		NativeEngine.FullFileSystem.AddProjectPath( "baked-lightmap-save", Project.NativeSearchPath( project ) );
		var scene = new Scene();
		var loaded = new Scene();
		try
		{
			SceneFile saved;
			using ( scene.Push() )
			{
				scene.Editor = new Session( scene, new Folder( project, "bake_scene_data" ) );
				scene.CreateObject().Components.Create<DirectionalLight>().WorldRotation = Rotation.From( 60, 30, 0 );
				var floor = new PolygonMesh();
				floor.AddFace( floor.AddVertex( new Vector3( -64, -64, 0 ) ), floor.AddVertex( new Vector3( 64, -64, 0 ) ), floor.AddVertex( new Vector3( 64, 64, 0 ) ), floor.AddVertex( new Vector3( -64, 64, 0 ) ) );
				scene.CreateObject().Components.Create<MeshComponent>().Mesh = floor;

				scene.LightingMode = SceneLightingMode.Lightmap;
				(scene.Lightmap.Size, scene.Lightmap.Quality, scene.Lightmap.Bounces, scene.Lightmap.AmbientOcclusion, scene.Lightmap.Denoise) = (BakedLightmap.LightmapSize.Size512, BakedLightmap.BakeQuality.Low, 0, 0, false);
				await scene.Lightmap.Bake();
				saved = scene.CreateSceneFile();
			}

			var lightmaps = Path.Combine( project, "bake_scene_data", "lightmaps" );
			int Format( string name ) => BitConverter.ToInt32( File.ReadAllBytes( Path.Combine( lightmaps, $"{name}.dds" ) ), 128 );
			Assert.AreEqual( 28, Format( "indices" ), "indices are exact RGBA8" );
			Assert.AreEqual( 98, Format( "strengths" ), "strengths are BC7" );
			Assert.AreEqual( 98, Format( "direction" ), "direction is BC7" );
			Assert.AreEqual( 10, Format( "irradiance" ), "irradiance is half floats" );
			CollectionAssert.AreEqual( Array.Empty<string>(), Directory.GetFiles( project, "*_c", SearchOption.AllDirectories ), "a compiled file was written" );

			using ( loaded.Push() )
			{
				Assert.IsTrue( loaded.Load( saved ) );
				var textures = loaded.Lightmap?.Textures;
				Assert.IsNotNull( textures, "the scene loaded no lightmap" );
				foreach ( var texture in new[] { textures.Indices, textures.Strengths, textures.Irradiance, textures.Direction } )
				{
					Assert.IsTrue( texture.IsValid() && !texture.IsError, $"{texture?.ResourcePath} didn't load" );
					StringAssert.EndsWith( texture.ResourcePath, ".vtex" );
				}

				Assert.AreEqual( ImageFormat.BC7, textures.Strengths.ImageFormat );
				var floor = (SceneObject)typeof( MeshComponent ).GetField( "_sceneObject", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic ).GetValue( loaded.GetAll<MeshComponent>().Single() );
				Assert.AreSame( textures, floor?.Lightmap, "the floor isn't lit from the lightmap" );
			}
		}
		finally
		{
			loaded.Destroy();
			scene.Destroy();
			Directory.Delete( project, true );
		}
	} );

	sealed class Folder( string project, string name ) : Editor.SceneFolder
	{
		readonly LocalFileSystem files = new( Directory.CreateDirectory( Path.Combine( project, name ) ).FullName );

		public override string WriteFile( string filename, byte[] data )
		{
			files.WriteAllBytes( filename, data );

			// As the editor's scene folder registers what it writes, for the bake to load it at once
			NativeEngine.g_pResourceSystem.InvalidateDatabase();
			return $"{name}/{filename.TrimStart( '/' )}";
		}
	}

	sealed class Session( Scene scene, Editor.SceneFolder folder ) : Scene.ISceneEditorSession
	{
		Scene Scene.ISceneEditorSession.Scene => scene;
		bool Scene.ISceneEditorSession.HasUnsavedChanges { get; set; }
		SelectionSystem Scene.ISceneEditorSession.Selection { get; } = new();
		BaseFileSystem Scene.ISceneEditorSession.TransientFilesystem => null;
		Editor.SceneFolder Scene.ISceneEditorSession.GetSceneFolder() => folder;
		void Scene.ISceneEditorSession.AddSelectionUndo() { }
		void Scene.ISceneEditorSession.OnEditLog( string name, object source ) { }
		void Scene.ISceneEditorSession.FrameTo( in BBox box ) { }
		void Scene.ISceneEditorSession.Save( bool forceSaveAs ) { }
		void Scene.ISceneEditorSession.RecordChange( SerializedProperty property ) { }
		void Scene.ISceneEditorSession.AddUndo( string name, Action undo, Action redo ) { }
		ISceneUndoScope Scene.ISceneEditorSession.UndoScope( string name ) => null;
		IEnumerable<object> Scene.ISceneEditorSession.GetSelection() => [];
	}
}

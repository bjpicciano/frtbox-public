namespace Frtbox.Test.Editor;

static class Scripts
{
	public const string Status = """
		var mainWindow = typeof( Editor.EditorMainWindow ).GetField( "Current", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic )?.GetValue( null ) as Editor.EditorMainWindow;
		return System.Text.Json.JsonSerializer.Serialize( new
		{
			project = Sandbox.Project.Current?.Config?.FullIdent,
			mainWindow = mainWindow is not null,
			visible = mainWindow?.Visible ?? false,
			scene = Editor.SceneEditorSession.Active?.Scene?.Source?.ResourcePath,
		} );
		""";

	public const string EditAndSave = """
		var session = Editor.SceneEditorSession.Active;
		var cube = session.Scene.Children.First( x => x.Name == "Cube" );

		using ( session.UndoScope( "Rename" ).WithGameObjectChanges( cube, GameObjectUndoFlags.Properties ).Push() )
			cube.Name = "Crate";

		var collider = cube.Components.Get<BoxCollider>();
		using ( session.UndoScope( "Change Scale" ).WithComponentChanges( collider ).Push() )
			TypeLibrary.GetSerializedObject( collider ).GetProperty( nameof( BoxCollider.Scale ) ).SetValue( new Vector3( 12, 34, 56 ) );

		using ( session.UndoScope( "Add Component" ).WithComponentCreations().Push() )
			cube.Components.Create( TypeLibrary.GetType<SpawnPoint>() );

		var body = cube.Components.Get<Rigidbody>();
		using ( session.UndoScope( "Remove Component" ).WithComponentDestructions( body ).Push() )
			body.Destroy();

		var edited = session.HasUnsavedChanges;
		session.Save( false );
		return System.Text.Json.JsonSerializer.Serialize( new { edited, saved = !session.HasUnsavedChanges } );
		""";

	public const string PlayAndStop = """
		var session = Editor.SceneEditorSession.Active;
		var sceneFile = System.IO.Path.Combine( Sandbox.Project.Current.GetAssetsPath(), session.Scene.Source.ResourcePath );
		var before = System.IO.File.ReadAllText( sceneFile );

		Editor.EditorScene.Play( session );
		var playing = false;
		for ( int waited = 0; waited < 60000 && !playing; waited += 100 ) { await Task.Delay( 100 ); playing = Sandbox.Game.IsPlaying && Sandbox.Game.ActiveScene is { IsLoading: false }; }
		var objects = Sandbox.Game.ActiveScene?.GetAllObjects( true ).Count() ?? 0;
		await Task.Delay( 2000 );

		// The key goes in where the play view's does, and F2's binding toggles the console
		var engine = typeof( Sandbox.Game ).Assembly;
		var f2 = Enum.Parse( Type.GetType( "NativeEngine.ButtonCode, Sandbox.System" ), "KEY_F2" );
		var onKey = engine.GetType( "Sandbox.Engine.InputRouter" ).GetMethod( "OnKey", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public );
		var developerMode = AppDomain.CurrentDomain.GetAssemblies().Select( x => x.GetType( "Sandbox.UI.Dev.DeveloperMode" ) ).FirstOrDefault( x => x is not null )?.GetProperty( "Open" );
		async Task<bool> F2()
		{
			foreach ( var down in new[] { true, false } ) onKey.Invoke( null, new object[] { f2, f2, down, false } );
			await Task.Delay( 500 );
			return developerMode is not null && (bool)developerMode.GetValue( null );
		}
		var console = await F2() && !await F2();

		Editor.EditorScene.Stop();
		for ( int waited = 0; waited < 30000 && Sandbox.Game.IsPlaying; waited += 100 ) await Task.Delay( 100 );
		return System.Text.Json.JsonSerializer.Serialize( new { playing, objects, console, stopped = !Sandbox.Game.IsPlaying, sameFile = System.IO.File.ReadAllText( sceneFile ) == before } );
		""";

	// The preview's material is the graph compiled into the editor's temporary folder; its sphere is drawn once the surface compiles
	public const string ShaderGraphPreview = """
		var asset = Editor.AssetSystem.FindByPath( System.IO.Path.Combine( Sandbox.Project.Current.GetAssetsPath(), "preview.shdrgrph" ) );
		Editor.IAssetEditor.OpenInEditor( asset, out var window );
		var all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
		object Field( string name ) { for ( var t = window.GetType(); t is not null; t = t.BaseType ) if ( t.GetField( name, all ) is { } f ) return f.GetValue( window ); return null; }
		var panel = Field( "_preview" );
		var preview = panel.GetType().GetProperty( "Preview" ).GetValue( panel );
		var graph = Field( "_graph" );
		Material Shown() => (Material)preview.GetType().GetProperty( "Material" ).GetValue( preview );

		// The sphere's pixel and the background's beside it on the same row, once the compile after `edited` shows a new material
		// and `done`: given up when the compile ends without one, or a minute and a half after it shows
		async Task<(Color Sphere, Color Background)> Frame( Material edited, Func<Color, Color, bool> done )
		{
			var scene = (Scene)preview.GetType().GetProperty( "Scene" ).GetValue( preview );
			(Color, Color) last = default;
			int? shownAt = null;
			for ( int waited = 0; waited < 180000; waited += 500 )
			{
				await Task.Delay( 500 );
				var compiling = (bool)Field( "_isCompiling" ) || (bool)Field( "_isPendingCompile" );
				if ( Shown() is not { } shown || shown == edited || !shown.Name.Contains( "_generated" ) )
				{
					if ( compiling ) continue;
					break;
				}
				if ( compiling ) continue;
				shownAt ??= waited;
				var bitmap = new Bitmap( 64, 64 );
				scene.Camera.RenderToBitmap( bitmap );
				last = (bitmap.GetPixel( 26, 38 ), bitmap.GetPixel( 2, 38 ));
				if ( done( last.Item1, last.Item2 ) || waited - shownAt > 90000 ) break;
			}
			return last;
		}

		bool Drawn( Color sphere, Color background ) => Math.Abs( sphere.r - background.r ) + Math.Abs( sphere.g - background.g ) + Math.Abs( sphere.b - background.b ) > 0.3f;
		bool Red( Color sphere ) => sphere.r > 0.5f && sphere.g < 0.3f && sphere.b < 0.3f;
		// primary_green_color.tga is rgb( 56, 160, 80 )
		bool Green( Color sphere ) => sphere.g > 0.45f && sphere.g > sphere.r + 0.2f && sphere.g > sphere.b + 0.15f;
		string Report( bool drawn, bool red, bool textured, params Color[] frames ) => System.Text.Json.JsonSerializer.Serialize( new { material = Shown()?.Name, drawn, red, textured, frames = string.Join( " | ", frames ) } );

		var opened = await Frame( null, Drawn );
		if ( !Drawn( opened.Sphere, opened.Background ) ) return Report( false, false, false, opened.Sphere, opened.Background );

		// Into Albedo, unsaved
		var nodes = window.GetType().Assembly;
		var result = ((System.Collections.IEnumerable)graph.GetType().GetProperty( "Nodes" ).GetValue( graph )).Cast<object>().First( n => n.GetType().Name == "Result" );
		object Node( string type ) { var node = Activator.CreateInstance( nodes.GetTypes().First( t => t.FullName == $"Editor.ShaderGraph.Nodes.{type}" ) ); graph.GetType().GetMethod( "AddNode" ).Invoke( graph, new[] { node } ); return node; }
		async Task<Color> IntoAlbedo( object node, Func<Color, bool> looks )
		{
			var albedo = result.GetType().GetProperty( "Albedo" );
			object input = Activator.CreateInstance( albedo.PropertyType );
			albedo.PropertyType.GetProperty( "Identifier" ).SetValue( input, node.GetType().GetProperty( "Identifier" ).GetValue( node ) );
			albedo.PropertyType.GetProperty( "Output" ).SetValue( input, "Result" );
			albedo.SetValue( result, input );
			var before = Shown();
			window.GetType().GetMethod( "SetDirty", all ).Invoke( window, new object[] { true } );
			return (await Frame( before, ( sphere, _ ) => looks( sphere ) )).Sphere;
		}

		var color = Node( "Float4" );
		color.GetType().GetProperty( "Value" ).SetValue( color, Color.Red );
		var red = await IntoAlbedo( color, Red );
		if ( !Red( red ) ) return Report( true, false, false, opened.Sphere, red );

		// A texture made in the editor's temporary folder from a core image
		var texture = Node( "TextureSampler" );
		texture.GetType().GetProperty( "Image" ).SetValue( texture, "materials/dev/primary_green_color.tga" );
		var green = await IntoAlbedo( texture, Green );
		return Report( true, true, Green( green ), opened.Sphere, red, green );
		""";

	public const string BakeProbe = """
		var session = Editor.SceneEditorSession.Active;
		var probe = session.Scene.CreateObject().Components.Create<EnvmapProbe>();
		probe.Mode = EnvmapProbe.EnvmapProbeMode.Baked;
		session.HasUnsavedChanges = true;
		session.Save( false );
		await probe.Bake();
		var texture = probe.BakedTexture;
		return System.Text.Json.JsonSerializer.Serialize( new { path = texture?.ResourcePath, error = texture?.IsError, cube = texture?.Depth == 6, width = texture?.Width, size = (int)probe.Resolution } );
		""";
}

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
		var path = System.IO.Path.Combine( Sandbox.Project.Current.GetAssetsPath(), "preview.shdrgrph" );
		Editor.IAssetEditor.OpenInEditor( Editor.AssetSystem.FindByPath( path ), out _ );
		var statics = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
		Type Type( string name ) => AppDomain.CurrentDomain.GetAssemblies().Select( a => a.GetType( name ) ).Last( t => t is not null );
		var tools = Type( "Editor.ShaderGraph.GraphTools" );
		var file = (string)Type( "Editor.ShaderGraph.GraphAssets" ).GetMethod( "Resolve", statics ).Invoke( null, new object[] { path, true } );
		var openGraph = Type( "Editor.ShaderGraph.ShaderGraphWindow" ).GetMethod( "FindOpenGraph", statics );
		var capture = Type( "Editor.ShaderGraph.SurfacePreview" ).GetMethod( "Capture", statics );
		System.Text.Json.Nodes.JsonNode Json( object value ) => System.Text.Json.JsonSerializer.SerializeToNode( value );
		// Upstream's graph tools, which edit the open tab's document
		async Task<object> Tool( string name, params object[] args )
		{
			var task = (Task)tools.GetMethods( statics ).First( m => m.Name == name && m.GetParameters().Length == args.Length ).Invoke( null, args );
			await task;
			return task.GetType().GetProperty( "Result" ).GetValue( task );
		}

		// The tab is open once its graph has loaded
		for ( int waited = 0; openGraph.Invoke( null, new object[] { file } ) is null && waited < 60000; waited += 250 ) await Task.Delay( 250 );
		if ( openGraph.Invoke( null, new object[] { file } ) is null ) return "{\"open\":false}";

		// The sphere's pixel and the background's beside it on the same row, drawn by the tab's preview from its document
		async Task<(Color Sphere, Color Background)> Frame()
		{
			var png = await (Task<byte[]>)capture.Invoke( null, new object[] { file, 64, null, null, false, 0f } );
			var bitmap = Bitmap.CreateFromBytes( png );
			return (bitmap.GetPixel( 32, 32 ), bitmap.GetPixel( 2, 32 ));
		}

		bool Drawn( Color sphere, Color background ) => Math.Abs( sphere.r - background.r ) + Math.Abs( sphere.g - background.g ) + Math.Abs( sphere.b - background.b ) > 0.3f;
		bool Red( Color sphere ) => sphere.r > 0.5f && sphere.g < 0.3f && sphere.b < 0.3f;
		// primary_green_color.tga is rgb( 56, 160, 80 )
		bool Green( Color sphere ) => sphere.g > 0.45f && sphere.g > sphere.r + 0.2f && sphere.g > sphere.b + 0.15f;
		string Report( bool drawn, bool red, bool textured, params Color[] frames ) => System.Text.Json.JsonSerializer.Serialize( new { open = true, drawn, red, textured, frames = string.Join( " | ", frames ) } );

		var opened = await Frame();
		if ( !Drawn( opened.Sphere, opened.Background ) ) return Report( false, false, false, opened.Sphere, opened.Background );

		// Into Albedo
		var graph = Json( await Tool( "InspectAsync", file, false ) );
		var revision = (string)graph["revision"];
		var output = (string)graph["output"];
		async Task<Color> IntoAlbedo( string type, Func<string, Task> set )
		{
			var added = Json( await Tool( "AddNode", file, revision, type, null, null, null ) );
			revision = (string)added["revision"];
			var id = (string)added["id"];
			await set( id );
			revision = (string)await Tool( "Connect", file, revision, output, "Albedo", id, "Result" );
			return (await Frame()).Sphere;
		}

		var red = await IntoAlbedo( "Color", async id => revision = (string)await Tool( "SetValue", file, revision, id, new float[] { 1, 0, 0, 1 } ) );
		if ( !Red( red ) ) return Report( true, false, false, opened.Sphere, red );

		// A texture made in the editor's temporary folder from a core image
		var green = await IntoAlbedo( "TextureSampler", async id => revision = (string)await Tool( "SetImage", file, revision, id, "materials/dev/primary_green_color.tga" ) );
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

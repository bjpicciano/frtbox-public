using System.Runtime.InteropServices;

namespace Sandbox;

// The closed renderer's debug views of where scene objects are, which the editor's Debug menu and the dev tools switch on by these names.
[Expose]
sealed class SceneObjectBounds : GameObjectSystem<SceneObjectBounds>
{
	[ConVar( "sc_visualize_sceneobjects", ConVarFlags.Protected | ConVarFlags.Cheat, Help = "Draw every scene object's bounds" )]
	static bool Visualize { get; set; }

	[ConVar( "r_showsceneobjectbounds", ConVarFlags.Protected | ConVarFlags.Cheat, Help = "Draw every scene object's bounds" )]
	static bool Show { get; set; }

	static readonly int[] BoxEdges = [0, 1, 1, 3, 3, 2, 2, 0, 4, 5, 5, 7, 7, 6, 6, 4, 0, 4, 1, 5, 2, 6, 3, 7];

	readonly List<Vector3> vertices = [];
	readonly List<int> edges = [];

	public SceneObjectBounds( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, -1, Draw, "SceneObjectBounds" );
	}

	void Draw()
	{
		if ( !Visualize && !Show ) return;
		if ( !Scene.HasSceneWorld ) return;

		vertices.Clear();
		edges.Clear();
		foreach ( var so in Scene.SceneWorld.SceneObjects )
		{
			// Overlays are drawings over the scene, this one's own lines among them
			if ( !so.RenderingEnabled || so.RenderLayer != SceneRenderLayer.Default ) continue;

			var box = so.Bounds;
			var first = vertices.Count;
			for ( int i = 0; i < 8; i++ )
				vertices.Add( new Vector3( (i & 1) == 0 ? box.Mins.x : box.Maxs.x, (i & 2) == 0 ? box.Mins.y : box.Maxs.y, (i & 4) == 0 ? box.Mins.z : box.Maxs.z ) );
			foreach ( var edge in BoxEdges ) edges.Add( first + edge );
		}

		if ( vertices.Count > 0 ) Scene.DebugOverlay.Lines( CollectionsMarshal.AsSpan( vertices ), CollectionsMarshal.AsSpan( edges ), Color.Yellow, Transform.Zero );
	}
}

using System;

namespace Editor.Mcp;

// Hammer's agent tools are removed (RemovedUpstreamPaths), but a map's conversion to a scene needs no Hammer
[McpToolset( "scenefile" )]
internal static class MapTools
{
	[McpTool( "convert_map_to_scene" )]
	[Description( "Convert a Hammer map (.vmap) into a new .scene of editable game objects and meshes. Maps can't be opened or edited in this engine: this is how a map's content comes in. Prefabs the map places from other maps become .prefab assets beside the scene, and the map is left as it is. Returns the scene's path, the prefabs written and warnings for what didn't convert. Open the scene with open_scene." )]
	public static async Task<object> ConvertMapToScene(
		[Description( "The map's asset path, e.g. 'maps/level.vmap'. asset_search with type vmap finds maps." )] string map,
		[Description( "The new scene's filename, absolute or relative to the project's assets. It must not exist yet." )] string path )
	{
		var asset = AssetSystem.FindByPath( map );
		if ( asset is null || !string.Equals( asset.AssetType?.FileExtension, "vmap", StringComparison.OrdinalIgnoreCase ) )
			throw new Exception( $"No map asset at '{map}'. asset_search with type vmap finds maps." );

		var result = await MapEditor.MapSceneImporter.ImportAsync( asset, path );
		return new { Scene = result.Scene.ResourcePath, result.Prefabs, result.Warnings };
	}
}

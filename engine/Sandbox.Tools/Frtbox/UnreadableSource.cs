using System;
using System.IO;
using System.Text.Json;

namespace Frtbox;

// A scene or prefab is read from its source, where s&box's would be a compiled file: one whose source isn't a JSON object would throw while the editor opens, or open as an empty session whose save replaces the file.
internal static class UnreadableSource
{
	internal static bool Of( string path )
	{
		if ( Editor.AssetSystem.FindByPath( path ) is not { AssetType.FileExtension: "scene" or "prefab" } asset ) return false;

		var source = asset.GetSourceFile( true );
		if ( string.IsNullOrEmpty( source ) || !File.Exists( source ) ) return false;

		string why;
		try
		{
			using var document = JsonDocument.Parse( Editor.SceneSource.ReadJson( source, out _ ), new JsonDocumentOptions { MaxDepth = 512 } );
			if ( document.RootElement.ValueKind == JsonValueKind.Object ) return false;
			why = "it isn't a JSON object";
		}
		catch ( Exception e ) when ( e is JsonException or IOException or UnauthorizedAccessException )
		{
			why = e.Message;
		}

		Log.Warning( $"Couldn't open {path}: {why}" );
		return true;
	}
}

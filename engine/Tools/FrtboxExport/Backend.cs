using System.Text.Json.Nodes;

namespace Frtbox.Export;

interface IAssetShipping
{
	JsonObject Prepare( string folder, bool keepSources, bool server );
}

sealed class ImportCacheShipping : IAssetShipping
{
	public JsonObject Prepare( string folder, bool keepSources, bool server ) => Bake.Run( folder, keepSources, server );
}

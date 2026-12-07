using Frtbox.Import.Models;

namespace Frtbox.Backend.Animation;

internal sealed class AnimationModule : IBackendModule
{
	public void Initialize() => RegisterPlaceholder();

	internal static void RegisterPlaceholder()
	{
		ProceduralModels.Register( PlaceholderModel.ResourcePath, ( path, importer ) => PlaceholderModel.Build( path, importer ) );
		PlaceholderGarments.Register();
	}
}

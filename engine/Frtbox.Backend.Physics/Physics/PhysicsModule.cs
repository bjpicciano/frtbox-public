namespace Frtbox.Backend.Physics;

internal sealed class PhysicsModule : IBackendModule
{
	public void Initialize() => Render.Material.SurfaceIndex = name => SurfacePropertyController.Instance.Find( name )?.Index ?? -1;
}

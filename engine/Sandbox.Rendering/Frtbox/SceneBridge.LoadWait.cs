namespace Sandbox.Rendering.Bridge;

internal sealed partial class SceneBridge
{
	// The load waits only for this unseen render (BorealisVulkanRenderBackend.WaitForContent): it renders at once rather than every few frames, as a loading frame can take half a second
	static bool LoadWaitsOnlyForThis( Scene scene, Borealis.Backend.BackendDevice services ) => GameLoading( scene ) && !services.CompilingShaders && !services.StreamingTextures;
}

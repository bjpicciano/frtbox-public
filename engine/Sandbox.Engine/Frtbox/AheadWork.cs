namespace Frtbox;

internal static class AheadWork
{
	/// <summary>
	/// For a shutdown once the render thread has stopped: work done ahead of use (precompiling assemblies, Json's type infos, pipelines and parts made ahead of draws) stops at its next step rather than keeping every core busy through the teardown.
	/// </summary>
	internal static void Stop()
	{
		Sandbox.ReflectionUtility.StopPreJIT();
		Sandbox.Json.WarmUpCts?.Cancel();
		(Sandbox.RenderBackend.Default as Sandbox.BorealisVulkanRenderBackend)?.StopAheadWork();
	}
}

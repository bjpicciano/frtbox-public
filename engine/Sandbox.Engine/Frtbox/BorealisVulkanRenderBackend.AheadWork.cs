namespace Sandbox;

internal sealed partial class BorealisVulkanRenderBackend
{
	/// <summary>Start and queue no more pipelines or parts ahead of draws, once nothing draws, and stop the builders of a device this owns.</summary>
	internal void StopAheadWork() => services.StopAheadWork( stopDeviceBuilders: ownsDevice );

	// The frames that waited for a pipeline as the reveal starts, so the first frame drawn behind the screen isn't counted as still making
	static long FramesWithWaitsNow() => (RenderBackend.Default as BorealisVulkanRenderBackend)?.services is { } current ? current.Gpu.DeferredPipelines.FramesWithWaits : -1;
}

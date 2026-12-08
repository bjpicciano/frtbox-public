namespace Borealis.Vulkan;

public sealed partial class Device
{
	readonly bool standaloneGame;

	/// <inheritdoc cref="DeviceOptions.StandaloneGame"/>
	public bool StandaloneGame => standaloneGame;

	static int FewerBuilderCount => Math.Clamp( Environment.ProcessorCount / 2, 2, 8 );

	/// <summary>
	/// Stop the builder and optimised-link threads for good, each finishing what it's making; what's still queued isn't made, and a draw that would wait for a pipeline they make skips. For a host about to dispose the device once nothing draws: what they have queued ahead would otherwise keep them busy until <see cref="Dispose"/> reached them.
	/// </summary>
	public void StopBackgroundBuilds()
	{
		StopBuilding();
		StopOptimising();
	}
}

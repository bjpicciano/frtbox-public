namespace Borealis.Vulkan;

public sealed partial class DeviceOptions
{
	/// <summary>
	/// The device draws a game played on its own, whose main, frame and content threads need the cores through a load more than the pipelines and parts it makes ahead do: fewer pipeline builder threads (half the logical processors, at most eight, rather than all but two, at most twelve), parts made ahead limited by processor count while the builders yield (<see cref="Device.BuildersYield"/>) on Windows too, and in Borealis.Backend no generic parts for a surface compiled in the background that nothing asked for, and no core pass modules read beyond the stages earlier runs drew with. An editor keeps all of them, for its many shaders and the surfaces and passes its tools draw.
	/// </summary>
	public bool StandaloneGame { get; init; }
}

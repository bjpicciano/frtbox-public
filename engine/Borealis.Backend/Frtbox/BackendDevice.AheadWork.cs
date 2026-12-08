using System.Threading.Tasks;

namespace Borealis.Backend;

public sealed partial class BackendDevice
{
	// The engine's stand-in shaders each wait for their own stages to be read before they queue their pipelines, so a few go at once; more would take the cores the start-up's main and content threads need
	static readonly ParallelOptions AFewAtOnce = new() { MaxDegreeOfParallelism = Math.Clamp( Environment.ProcessorCount / 4, 1, 4 ) };

	/// <summary>
	/// For a host shutting down once nothing draws: start and queue no more pipelines or parts ahead of draws, the load's and the last run's alike, without waiting for them, and with <paramref name="stopDeviceBuilders"/> (a host that owns <see cref="Gpu"/>) stop the device's builders. Made ahead, they would keep cores busy until <see cref="Dispose"/> reached them.
	/// </summary>
	public void StopAheadWork( bool stopDeviceBuilders )
	{
		stopLoadPipelines = true;
		surfaces?.StopAheadWork();
		if ( stopDeviceBuilders ) Gpu.StopBackgroundBuilds();
	}
}

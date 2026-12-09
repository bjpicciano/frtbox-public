using System.Diagnostics;
using Sandbox;

namespace BorealisTests;

[TestClass]
[DoNotParallelize]
public class FrameLatencyGapTests
{
	static readonly long Start = Stopwatch.GetTimestamp();
	static long At( double ms ) => Start + (long)(ms * Stopwatch.Frequency / 1000);

	static void HandOver( ulong frame, double drawMs )
	{
		BorealisVulkanFrameLatency.InputSampled( frame );
		BorealisVulkanFrameLatency.HandedOver( frame );
		BorealisVulkanFrameLatency.Drawn( frame, drawMs );
	}

	[TestMethod]
	public void GapsTheSleepLeftDontLengthenTheNext()
	{
		static double Planned( double interval )
		{
			BorealisVulkanFrameLatency.ResetForTests();
			for ( ulong f = 1; f <= 22; f++ )
			{
				HandOver( f, 1 );
				if ( f <= 20 ) BorealisVulkanFrameLatency.GpuFinished( f, At( 1000 - (20 - f) * interval ) );
			}
			return BorealisVulkanFrameLatency.PlannedSleep( 22, At( 1002 ), loading: false, gpuBusyMs: 2.8 );
		}

		var fed = Planned( 2.8 );
		Assert.IsTrue( fed > 0, $"slept {fed:F2} ms" );
		Assert.AreEqual( fed, Planned( 3.2 ), 0.01, "an idle GPU's longer intervals lengthened the sleep" );
	}
}

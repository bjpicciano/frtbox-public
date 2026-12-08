using Borealis.Slang;
using System.Threading;
using System.Threading.Tasks;

namespace Borealis.Backend;

public sealed partial class SurfaceShaders
{
	bool aheadStopped;

	/// <summary>Whether <see cref="StopAheadWork"/> was called or <see cref="Dispose"/> has begun: work made ahead that hasn't started is skipped, and none is queued.</summary>
	internal bool AheadStopped => Volatile.Read( ref aheadStopped ) || Volatile.Read( ref disposed );

	/// <summary>Start and queue no more pipelines or parts ahead of draws, without waiting for what's being made, for a host shutting down once nothing draws.</summary>
	internal void StopAheadWork() => Volatile.Write( ref aheadStopped, true );

	// In a standalone game (Device.StandaloneGame), a program compiled in the background (Mount) that no material or draw has asked for yet queues no parts: a game draws few of the default surfaces, and the parts of all of them would hold the builders through its load. The first material or draw to ask for it queues them (SurfaceProgram.PrepareNoted). An editor keeps them queued, for the surfaces its tools draw with no material noting them
	bool PartsAsked( string file, bool background, CompilePriority priority, SurfaceProgram program )
	{
		lock ( programs )
		{
			var asked = !device.Gpu.StandaloneGame || !background || priority.Urgent || notes.GetValueOrDefault( file ) != 0;
			if ( !asked ) program.DeferFallbacks();
			return asked && !AheadStopped;
		}
	}
}

internal sealed partial class SurfaceProgram
{
	int fallbacksDeferred;

	internal void DeferFallbacks() => Volatile.Write( ref fallbacksDeferred, 1 );

	/// <summary>A material noted the program or a draw asked for it: <see cref="PrepareParts"/>, and the generic parts of every pass (<see cref="QueueProgramFallbackParts"/>) if its compile left them (<see cref="DeferFallbacks"/>).</summary>
	internal void PrepareNoted()
	{
		if ( device.Surfaces.AheadStopped ) return;
		PrepareParts();
		if ( Interlocked.Exchange( ref fallbacksDeferred, 0 ) == 1 ) QueueProgramFallbackParts();
	}

	// The manifest's pipelines are made whole a few at once across programs: a thread-pool task each would compile a run's manifest on every core beside the builders
	static readonly TaskScheduler AheadBuilds = new ConcurrentExclusiveSchedulerPair( TaskScheduler.Default, Math.Clamp( Environment.ProcessorCount / 4, 1, 4 ) ).ConcurrentScheduler;
}

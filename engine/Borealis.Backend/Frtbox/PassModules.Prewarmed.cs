using System.Threading;

namespace Borealis.Backend;

public sealed partial class PassModules
{
	// The stages Prewarm read ahead: the modules and offline compiles earlier runs' draws asked for
	int stagesAhead;

	// Reading every core pass module (Warm) keeps a core busy through a standalone game's start, where the stages earlier runs drew with are a few of them. An editor reads them all, for its tools' passes no earlier run drew
	bool PrewarmFoundStages()
	{
		if ( !device.Gpu.StandaloneGame ) return false;
		Prewarm();
		return Volatile.Read( ref stagesAhead ) > 0;
	}
}

using System.Threading;

namespace Borealis.Backend;

public sealed partial class PassModules
{
	// The stages Prewarm read ahead: the modules and offline compiles earlier runs' draws asked for
	int stagesAhead;

#pragma warning disable CS0649 // Never set: upstream's PassModules.Mount.cs, which counts the compiled modules being mounted, reads no compiled files and isn't here
	int mounting;
#pragma warning restore CS0649

	// Reading every core pass module (Warm) keeps a core busy through a standalone game's start, where the stages earlier runs drew with are a few of them. An editor reads them all, for its tools' passes no earlier run drew
	bool PrewarmFoundStages()
	{
		if ( gpu is not { StandaloneGame: true } ) return false;
		Prewarm();
		return Volatile.Read( ref stagesAhead ) > 0;
	}
}

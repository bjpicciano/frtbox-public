using Sandbox.Engine;
using System;
using System.Threading.Tasks;

namespace Sandbox;

// An exported game's dedicated server (engine/Launcher/SboxStandaloneServer).
public class StandaloneServerAppSystem : AppSystem
{
	Task<bool> _load;

	public override void Init()
	{
		TestSystemRequirements();

		base.Init();

		Standalone.LoadFromExecutable();

		Application.IsStandalone = true;
		ContentWatches.Disabled = true;
		Application.AppId = Standalone.Manifest.AppId;

		log.Info( $"{Standalone.Manifest.Name} dedicated server" );

		CreateGame();

		InitGame( new AppSystemCreateInfo
		{
			WindowTitle = Standalone.Manifest.Name,
			Flags = AppSystemFlags.IsDedicatedServer | AppSystemFlags.IsGameApp | AppSystemFlags.IsConsoleApp
		}, Utility.CommandLine.Full );

		Standalone.IsLoadingGame = true;
		_load = IGameInstanceDll.Current.LoadGamePackageAsync( Standalone.Manifest.Ident, GameLoadingFlags.Host, default );
	}

	protected override bool RunFrame()
	{
		var running = base.RunFrame();

		if ( _load is { IsCompleted: true } )
		{
			Standalone.IsLoadingGame = false;
			if ( !_load.GetAwaiter().GetResult() )
			{
				log.Error( $"Failed to load {Standalone.Manifest.Ident}" );
				Environment.ExitCode = 1;
				_load = null;
				return false;
			}

			_load = null;
			log.Info( $"Hosting {Standalone.Manifest.Name}" );
		}

		return running;
	}
}

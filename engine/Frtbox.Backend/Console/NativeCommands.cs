using System;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Core;

// Not Frtbox.Backend.Console: that would hide System.Console from all backend code
namespace Frtbox.Backend.ConVars;

internal sealed class NativeCommand( string name, string help, Action<string> run ) : NativeObject, IConCommand
{
	string IConCommand.GetName() => name;
	string IConCommand.GetHelpText() => help;
	ConVarFlags_t IConCommand.GetFlags() => default;
	void IConCommand.Run( string command ) => run( command );
}

internal sealed class NativeCommands : IBackendModule
{
	public void Initialize()
	{
		Engine.Initialized += Register;
	}

	private static void Register()
	{
		Engine.Initialized -= Register;

		Add( "quit", "Quit the engine", _ => Engine.RequestExit() );
		Add( "exit", "Quit the engine", _ => Engine.RequestExit() );
		Add( "quit_after", "Quit the engine after this many more frames", QuitAfter );
	}

	static ulong quitAtFrame;

	static void QuitAfter( string command )
	{
		var words = (command ?? "").Split( ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		if ( words.Length == 0 || !int.TryParse( words[^1].Trim( '"' ), out var frames ) || frames < 0 )
		{
			Runtime.Log( "quit_after needs a number of frames" );
			return;
		}

		if ( quitAtFrame == 0 ) Engine.FrameFinished += CountDown;
		quitAtFrame = Platform.CurrentFrame + (ulong)frames;
	}

	static void CountDown()
	{
		if ( Platform.CurrentFrame < quitAtFrame ) return;
		Engine.FrameFinished -= CountDown;
		quitAtFrame = 0;
		Engine.RequestExit();
	}

	private static void Add( string name, string help, Action<string> run )
	{
		ManagedCall.ConVarSystem.RegisterNativeCommand( new NativeCommand( name, help, run ) );
	}
}

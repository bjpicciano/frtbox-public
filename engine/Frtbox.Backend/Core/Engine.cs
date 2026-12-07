using System;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

internal sealed class Engine : IEngineGlobalStatic, Ig_pEngineServiceMgrStatic
{
	// Logging may not be up yet when this is raised.
	public static event Action<AppSystemDict> Starting;

	public static bool IsInitialized { get; private set; }

	public static event Action Initialized;

	public static event Action FrameStarted;

	public static event Action FrameFinished;

	public static event Action ShuttingDown;

	public static Func<bool> ClientOutput { get; set; } = DefaultClientOutput;

	public static bool ExitRequested { get; private set; }

	static bool DefaultClientOutput()
	{
		var app = AppSystemDict.Current;
		if ( app is null || app.IsConsoleApp || app.DedicatedServer ) return false;

		ManagedCall.EngineLoop.OnClientOutput();
		return true;
	}

	bool IEngineGlobalStatic.SourceEngineUnitTestInit() => true;
	bool IEngineGlobalStatic.SourceEngineInitStartupWindow( ICMaterialSystem2AppSystemDict appDict )
	{
		RaiseStarting( appDict );
		return false;
	}

	bool IEngineGlobalStatic.SourceEnginePreInit( string commandLine, ICMaterialSystem2AppSystemDict appDict )
	{
		Platform.CommandLine = commandLine;
		ExitRequested = false;
		RaiseStarting( appDict );
		return true;
	}

	static bool started;

	public static void RaiseStarting( ICMaterialSystem2AppSystemDict appDict )
	{
		if ( started ) return;
		started = true;
		Starting?.Invoke( appDict as AppSystemDict ?? AppSystemDict.Current );
	}

	bool IEngineGlobalStatic.SourceEngineInit( ICMaterialSystem2AppSystemDict appDict )
	{
		RaiseInitialized();

		// Upstream leaves the console's configuration for its native engine to start: without this no key is bound and no saved variable read. After the variables it reads are registered (NativeConVars), and a game without the default bindings file still starts.
		var app = appDict as AppSystemDict ?? AppSystemDict.Current;
		ManagedCall.ConsoleConfig.Initialize( app is not { DedicatedServer: true }, app is { ToolsMode: true }, app is { IsConsoleApp: true } );
		return true;
	}

	bool IEngineGlobalStatic.SourceEnginePanelAppInit( ICMaterialSystem2AppSystemDict appDict, bool drawsScenes ) => RaiseInitialized();

	static bool RaiseInitialized()
	{
		Reports.RegisterCommands();
		MachineInfo.Report();
		IsInitialized = true;
		Initialized?.Invoke();
		return true;
	}

	void IEngineGlobalStatic.SourceEnginePanelAppFrame() => RunFrame();

	bool IEngineGlobalStatic.SourceEngineFrame( ICMaterialSystem2AppSystemDict appDict, double currentTime, double previousTime )
	{
		if ( ExitRequested ) return false;

		RunFrame();
		return !ExitRequested;
	}

	static void RunFrame()
	{
		Platform.CurrentFrame++;
		FrameStarted?.Invoke();
		ClientOutput?.Invoke();
		FrameFinished?.Invoke();
	}

	void IEngineGlobalStatic.SourceEngineShutdown( ICMaterialSystem2AppSystemDict appDict, bool forced )
	{
		ShuttingDown?.Invoke();
		Reports.WriteAll();
	}

	void Ig_pEngineServiceMgrStatic.ExitMainLoop() => RequestExit();

	public static void RequestExit() => ExitRequested = true;
}

using Frtbox.Backend.Bindings;
using NativeEngine;

namespace Frtbox.Backend.Core;

internal sealed class AppSystemDict : NativeObject, ICMaterialSystem2AppSystemDict
{
	public static AppSystemDict Current { get; private set; }

	public static event System.Action Created;

	public MaterialSystem2AppSystemDictFlags Flags { get; }
	public bool DedicatedServer { get; private set; }
	public bool ToolsMode { get; private set; }
	public bool TestMode { get; private set; }
	public bool StandaloneApp { get; private set; }
	public uint SteamAppId { get; private set; }
	public string ModGameSubdir { get; private set; } = "";
	public int InitializationPhase { get; private set; }

	public bool IsConsoleApp => Flags.HasFlag( MaterialSystem2AppSystemDictFlags.IsConsoleApp );

	public AppSystemDict( MaterialSystem2AppSystemDictCreateInfo info )
	{
		Flags = info.iFlags;
		SteamAppId = info.nSteamAppId;
		DedicatedServer = Flags.HasFlag( MaterialSystem2AppSystemDictFlags.IsDedicatedServer );
		StandaloneApp = Flags.HasFlag( MaterialSystem2AppSystemDictFlags.IsStandaloneGame );
		Current = this;
		Created?.Invoke();
	}

	protected override void OnFree()
	{
		if ( Current == this ) Current = null;
	}

	bool ICMaterialSystem2AppSystemDict.Init() => true;
	bool ICMaterialSystem2AppSystemDict.InitWithoutMaterialSystem() => true;
	bool ICMaterialSystem2AppSystemDict.InitFinishSetupMaterialSystem() => true;
	void ICMaterialSystem2AppSystemDict.StartBackgroundSystems() { }
	void ICMaterialSystem2AppSystemDict.PreShutdown() { }

	void ICMaterialSystem2AppSystemDict.SetInitializationPhase( int p ) => InitializationPhase = p;
	int ICMaterialSystem2AppSystemDict.GetInitializationPhase() => InitializationPhase;

	bool ICMaterialSystem2AppSystemDict.IsConsoleApp() => IsConsoleApp;
	bool ICMaterialSystem2AppSystemDict.IsGameApp() => Flags.HasFlag( MaterialSystem2AppSystemDictFlags.IsGameApp );

	void ICMaterialSystem2AppSystemDict.SetDedicatedServer( bool value ) => DedicatedServer = value;
	bool ICMaterialSystem2AppSystemDict.IsDedicatedServer() => DedicatedServer;

	void ICMaterialSystem2AppSystemDict.SetModGameSubdir( string dir ) => ModGameSubdir = dir ?? "";
	string ICMaterialSystem2AppSystemDict.GetModGameSubdir() => ModGameSubdir;
	string ICMaterialSystem2AppSystemDict.GetContentPath() => Platform.GameFolder;

	void ICMaterialSystem2AppSystemDict.SetInToolsMode() => ToolsMode = true;
	bool ICMaterialSystem2AppSystemDict.IsInToolsMode() => ToolsMode;
	bool ICMaterialSystem2AppSystemDict.IsInDeveloperMode() => ToolsMode;
	bool ICMaterialSystem2AppSystemDict.IsInVRMode() => false;

	void ICMaterialSystem2AppSystemDict.SetInTestMode() => TestMode = true;
	bool ICMaterialSystem2AppSystemDict.IsInTestMode() => TestMode;

	void ICMaterialSystem2AppSystemDict.SetInStandaloneApp() => StandaloneApp = true;
	bool ICMaterialSystem2AppSystemDict.IsStandaloneApp() => StandaloneApp;

	bool ICMaterialSystem2AppSystemDict.IsRunningOnCustomerMachine() => false;

	void ICMaterialSystem2AppSystemDict.SetSteamAppId( uint appId ) => SteamAppId = appId;
	uint ICMaterialSystem2AppSystemDict.GetSteamAppId() => SteamAppId;

	sealed class Factory : ICMaterialSystem2AppSystemDictStatic
	{
		ICMaterialSystem2AppSystemDict ICMaterialSystem2AppSystemDictStatic.Create( MaterialSystem2AppSystemDictCreateInfo createInfo ) => new AppSystemDict( createInfo );
	}
}

using System;
using System.Runtime.InteropServices;
using Frtbox.Backend.Core;

namespace Frtbox.Backend.Steam;

// Steam is off unless FRTBOX_STEAM=1, so nothing signs in to the machine's Steam account unasked; an exported standalone game with an app id has it on (README.md).
internal static class SteamPolicy
{
	public const string HowToTurnOn = "set FRTBOX_STEAM=1 to use it";

	// Said to a player's log, so no developer hint.
	public const string NoAppId = "the game has no Steam App ID";

	public static string WhyOff( string setting, string[] args, bool shippedGame, bool hasAppId = true )
	{
		if ( Array.IndexOf( args, "-nosteam" ) >= 0 ) return "-nosteam";
		if ( setting == "0" ) return "FRTBOX_STEAM=0";
		if ( setting == "1" ) return null;
		if ( shippedGame ) return hasAppId ? null : NoAppId;
		return HowToTurnOn;
	}

	public static string WhyOffHere() => WhyOff( Environment.GetEnvironmentVariable( "FRTBOX_STEAM" ), Arguments( Environment.GetCommandLineArgs(), Platform.CommandLine ), ShippedGame, Sandbox.Application.AppId != 0 );

	// The panel apps start the engine with -nosteam, which the process's arguments don't carry.
	public static string[] Arguments( string[] process, string engine ) =>
		string.IsNullOrEmpty( engine ) ? process : [.. process, .. engine.Split( ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries )];

	internal static bool ShippedGame => AppSystemDict.Current?.StandaloneApp == true || Sandbox.Application.IsStandalone;

	public static string Off( string api, string reason ) => reason == HowToTurnOn ? $"{api} off; {reason}" : $"{api} off: {reason}";

	const string LayersDisable = "VK_LOADER_LAYERS_DISABLE";
	const string SteamLayers = "VK_LAYER_VALVE_*";
	static string layersBefore;
	static bool layersSet;

	// Only a shipped game's players get Steam's overlay; elsewhere Fossilize would record pipelines into Steam's own install folder.
	public static bool SteamLayersAllowed( string whyOff, bool shippedGame ) => whyOff is null && shippedGame;

	// Only Steam's layers: the GPU vendors' implicit layers (hybrid-graphics device selection) stay. The loader reads this when the device's instance is created.
	public static void ApplyToVulkanLayers()
	{
		var skip = !SteamLayersAllowed( WhyOffHere(), ShippedGame );
		if ( skip && !layersSet )
		{
			layersBefore = Environment.GetEnvironmentVariable( LayersDisable );
			SetNative( LayersDisable, string.IsNullOrEmpty( layersBefore ) ? SteamLayers : $"{layersBefore},{SteamLayers}" );
			layersSet = true;
		}
		else if ( !skip && layersSet )
		{
			SetNative( LayersDisable, layersBefore );
			layersSet = false;
		}
	}

	// Off Windows .NET keeps its own copy of the environment, so libc's is set too.
	internal static void SetNative( string name, string value )
	{
		Environment.SetEnvironmentVariable( name, value );
		if ( OperatingSystem.IsWindows() ) return;
		if ( value is null ) unsetenv( name );
		else setenv( name, value, 1 );
	}

	[DllImport( "libc", CharSet = CharSet.Ansi )]
	static extern int setenv( string name, string value, int overwrite );

	[DllImport( "libc", CharSet = CharSet.Ansi )]
	static extern int unsetenv( string name );
}

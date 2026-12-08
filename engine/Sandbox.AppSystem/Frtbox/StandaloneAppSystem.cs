using Sandbox.Engine;
using System;

namespace Sandbox;

public partial class StandaloneAppSystem
{
	// A headless run draws nothing
	void CreatePlayerMenu()
	{
		if ( !Utility.CommandLine.HasSwitch( "-headless" ) ) CreateMenu();
	}

	int _testFrames;
	string _testScreenshot;

	private bool TestFramesDone()
	{
		var frames = Utility.CommandLine.GetSwitchInt( "-test-standalone-frames", 0 );
		if ( frames == 0 ) return true;

		var playing = Game.ActiveScene is { IsValid: true } && IGameInstance.Current is { IsLoading: false } && !LoadingScreen.IsVisible && !StandaloneLoadingScreen.IsShowing;
		if ( !playing || ++_testFrames < frames ) return false;
		if ( Application.IsHeadless ) return true;

		if ( _testScreenshot is null )
		{
			_testScreenshot = System.IO.Path.GetFullPath( ScreenshotService.RequestCapture() );
			log.Info( $"Test screenshot: {_testScreenshot}" );
			return false;
		}

		return Written( _testScreenshot ) || _testFrames > frames + 300;
	}

	// Whole: a PNG ends with its IEND chunk
	static bool Written( string png )
	{
		try
		{
			var bytes = System.IO.File.ReadAllBytes( png );
			return bytes.Length > 12 && bytes.AsSpan( bytes.Length - 8, 4 ).SequenceEqual( "IEND"u8 );
		}
		catch ( System.IO.IOException )
		{
			return false;
		}
	}
}

using System;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Steam.Native;
using Sandbox.SteamApi;

namespace Frtbox.Backend.Steam;

// Not offered: the Workshop belonged to Facepunch's app and package service (and publishing would write to Steam), and Steam's HTML surface is a Chromium the engine shouldn't depend on.

internal sealed unsafe class Workshop : IWorkshopStatic
{
	bool IWorkshopStatic.StartQuery( ulong requestId, string json, string cursor ) => false;
	void IWorkshopStatic.CancelQuery( ulong requestId ) { }
	void IWorkshopStatic.ShutdownClientQueries() { }

	ulong IWorkshopStatic.GetVote( ulong fileId ) => 0;
	WorkshopVote IWorkshopStatic.GetVoteResult( ulong call ) => default;
	ulong IWorkshopStatic.SetVote( ulong fileId, bool up ) => 0;
	Result IWorkshopStatic.GetVoteUpdateResult( ulong call ) => Result.Fail;
	ulong IWorkshopStatic.SetFavourite( ulong fileId, bool favourite ) => 0;
	Result IWorkshopStatic.GetFavouriteUpdateResult( ulong call ) => Result.Fail;

	string IWorkshopStatic.GetSubscribedJson() => "[]";
	string IWorkshopStatic.GetDownloadedJson() => "[]";
	bool IWorkshopStatic.MarkDownloadedItemAsUnused( ulong fileid ) => false;
	string IWorkshopStatic.GetItemJson( ulong fileid ) => null;
	bool IWorkshopStatic.DownloadItem( ulong fileid, bool highPriority ) => false;
	void IWorkshopStatic.SubscribeItem( ulong fileid ) { }
	void IWorkshopStatic.UnsubscribeItem( ulong fileid ) { }
	void IWorkshopStatic.StartPlaytimeTracking( ulong fileid ) { }
	void IWorkshopStatic.StopPlaytimeTracking( ulong fileid ) { }

	// No server downloads Workshop items, so none sets Steam's Workshop up (which makes its download folder)
	bool IWorkshopStatic.InitWorkshopForGameServer( string folder ) => false;
}

internal sealed class WorkshopPublishing : IWorkshopUpdateStatic
{
	ulong IWorkshopUpdateStatic.CreateCommunityItem() => 0;
	ulong IWorkshopUpdateStatic.CreateMtxItem() => 0;
	IWorkshopUpdate IWorkshopUpdateStatic.GetCreatedItem( ulong call ) => null;
	IWorkshopUpdate IWorkshopUpdateStatic.OpenCommunityItem( ulong itemId ) => null;
	Result IWorkshopUpdateStatic.GetDependencyResult( ulong call, bool add ) => Result.Fail;
}

internal sealed class RemoteStorage : IRemoteStorageStatic
{
	ulong IRemoteStorageStatic.DownloadPreview( ulong handle ) => 0;
	byte[] IRemoteStorageStatic.ReadDownloadedPreviewResult( ulong call, ulong expectedFile, int maxBytes ) => null;
}

internal sealed class HtmlSurface : IHtmlSurfaceStatic
{
	uint IHtmlSurfaceStatic.GetBrowserReadyResult( ulong call ) => 0;
	bool IHtmlSurfaceStatic.Initialize() => false;
	void IHtmlSurfaceStatic.Shutdown() { }
	ulong IHtmlSurfaceStatic.CreateBrowser( string userAgent ) => 0;
	void IHtmlSurfaceStatic.RemoveBrowser( uint browser ) { }
	void IHtmlSurfaceStatic.LoadURL( uint browser, string url ) { }
	void IHtmlSurfaceStatic.ExecuteJavascript( uint browser, string script ) { }
	void IHtmlSurfaceStatic.SetSize( uint browser, uint width, uint height ) { }
	void IHtmlSurfaceStatic.SetKeyFocus( uint browser, bool focused ) { }
	void IHtmlSurfaceStatic.SetBackgroundMode( uint browser, bool background ) { }
	void IHtmlSurfaceStatic.SetDPIScalingFactor( uint browser, float scale ) { }
	void IHtmlSurfaceStatic.SetKeyState( uint browser, uint key, Sandbox.KeyboardModifiers modifiers, bool pressed ) { }
	void IHtmlSurfaceStatic.KeyChar( uint browser, uint unicodeChar, Sandbox.KeyboardModifiers modifiers ) { }
	void IHtmlSurfaceStatic.SetMouseButtonState( uint browser, Sandbox.MouseButtons buttons, bool pressed ) { }
	void IHtmlSurfaceStatic.MouseMove( uint browser, int x, int y ) { }
	void IHtmlSurfaceStatic.MouseWheel( uint browser, int delta ) { }
}

// Only a shipped game's player screenshots reach the Steam library: the engine saves every capture, a test's or tool's too, through this call.
internal sealed unsafe class Screenshots : IScreenshotsStatic
{
	internal static bool MayAddToLibrary( bool shippedGame, string[] args, string captureSetting )
		=> shippedGame && Array.IndexOf( args, "-test-standalone-frames" ) < 0 && string.IsNullOrEmpty( captureSetting );

	bool IScreenshotsStatic.WriteScreenshot( IntPtr pixels, uint byteCount, int width, int height )
	{
		if ( !MayAddToLibrary( SteamPolicy.ShippedGame, Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable( "FRTBOX_CAPTURE" ) ) ) return false;
		if ( !Client.Ensure() || Client.Screenshots == IntPtr.Zero ) return false;
		return Api.Screenshots_WriteScreenshot( Client.Screenshots, (void*)pixels, byteCount, width, height ) != 0;
	}
}

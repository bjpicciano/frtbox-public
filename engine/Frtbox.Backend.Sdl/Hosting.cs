using Frtbox.Backend.Bindings;
using NativeEngine;
using CoreEngine = Frtbox.Backend.Core.Engine;

namespace Frtbox.Backend.Sdl;

// Off screen, windows never take the desktop's focus, cursor, clipboard or taskbar: the owner uses the desktop while tests and tools run
internal sealed class Hosting : IBackendModule
{
	public static bool Offscreen { get; } = Environment.GetEnvironmentVariable( "FRTBOX_WINDOW" ) is "offscreen"
		|| Environment.GetEnvironmentVariable( "FRTBOX_EDITOR_AUTOMATION" ) == "1";

	public void Initialize()
	{
		ManagedSdl.Install();
		if ( !Offscreen && !Runtime.Mode.HasFlag( HostMode.Test ) ) Core.Platform.Show = MessageBoxes.Show;
		Core.Platform.WindowOrigin = SdlProvider.WindowOrigin;

		var render = CoreEngine.ClientOutput;
		CoreEngine.ClientOutput = () =>
		{
			var output = render?.Invoke() ?? false;
			if ( output && GameWindowGlue.Current != IntPtr.Zero && ManagedCall.GameWindow.Present() ) Presented();
			return output;
		};

		// The cap is the engine's own pacer's ceiling (FRTBOX_FPS_MAX): one pacer, so a frame isn't held twice
		var cap = FrameCap();
		if ( cap <= 0 ) return;
		if ( !int.TryParse( Environment.GetEnvironmentVariable( "FRTBOX_FPS_MAX" ), out var ceiling ) || ceiling <= 0 || ceiling > cap )
			Environment.SetEnvironmentVariable( "FRTBOX_FPS_MAX", cap.ToString( System.Globalization.CultureInfo.InvariantCulture ) );
		Console.WriteLine( $"Frtbox.Backend.Sdl: frames capped at {Environment.GetEnvironmentVariable( "FRTBOX_FPS_MAX" )} per second" );
	}

	// 30 off screen and in a test host, so a run nobody watches never drives the GPU flat out
	static int FrameCap()
	{
		if ( int.TryParse( Environment.GetEnvironmentVariable( "FRTBOX_FRAME_CAP" ), out var set ) ) return Math.Max( set, 0 );
		return Offscreen || Runtime.Mode.HasFlag( HostMode.Test ) ? 30 : 0;
	}

	// FRTBOX_CAPTURE's PNG is saved on a worker: it is whole once it ends with its IEND chunk
	static readonly string captureFile = Environment.GetEnvironmentVariable( "FRTBOX_CAPTURE" );
	static readonly int captureFrame = int.TryParse( Environment.GetEnvironmentVariable( "FRTBOX_CAPTURE_FRAME" ), out var n ) ? n : 1;
	static int presented;
	static long firstPresented;
	static readonly Sandbox.Diagnostics.Logger log = new( "Hosting" );

	static void Presented()
	{
		if ( ++presented == 1 ) firstPresented = System.Diagnostics.Stopwatch.GetTimestamp();
		if ( Interlocked.Exchange( ref Capture.Requested, null ) is { } requested ) Save( requested );
		if ( presented == captureFrame && !string.IsNullOrEmpty( captureFile ) ) Save( captureFile );
	}

	static void Save( string file )
	{
		try
		{
			if ( Sandbox.RenderBackend.Default is not Sandbox.BorealisVulkanRenderBackend backend || Sandbox.Engine.GameWindow.Current?.Borealis?.Target is not { } target )
				throw new InvalidOperationException( "the game window isn't drawn through Borealis" );

			var pixels = System.Runtime.InteropServices.MemoryMarshal.AsBytes( backend.ReadPixels( target ).AsSpan() ).ToArray();
			Sandbox.ScreenshotService.SaveInBackground( pixels, Sandbox.ImageFormat.RGBA8888, target.Width, target.Height, file );
			log.Info( $"presented frame {presented}, {System.Diagnostics.Stopwatch.GetElapsedTime( firstPresented ).TotalSeconds:F2} s after the first: {file}" );
		}
		catch ( Exception e )
		{
			log.Warning( $"presented frame {presented} couldn't be captured: {e.Message}" );
		}
	}

	internal static void StartSdl()
	{
		if ( started ) return;
		started = true;
		_ = Api.Library;
		if ( Offscreen )
		{
			Borealis.Sdl.Sdl.SetHint( "SDL_WINDOW_ACTIVATE_WHEN_SHOWN", "0" );
			Borealis.Sdl.Sdl.SetHint( "SDL_WINDOW_ACTIVATE_WHEN_RAISED", "0" );
		}

		Borealis.Sdl.Sdl.Init();
	}

	static bool started;
}

[Provider( 2 )]
internal sealed class StartupWindow : IEngineGlobalStatic
{
	bool IEngineGlobalStatic.SourceEngineInitStartupWindow( ICMaterialSystem2AppSystemDict appDict )
	{
		CoreEngine.RaiseStarting( appDict );
		Hosting.StartSdl();
		return true;
	}
}

internal sealed class GameWindowGlue : IGameWindowNativeStatic
{
	IntPtr IGameWindowNativeStatic.FromNativeHandle( IntPtr window )
	{
		lock ( SdlProvider.Windows )
		{
			foreach ( var w in SdlProvider.Windows )
			{
				if ( SdlProvider.Hwnd( w ) == window ) return w;
			}
		}

		return IntPtr.Zero;
	}

	// SDL delivers the window's input as events, which managed code polls (Sdl.PollEvent): nothing to attach
	void IGameWindowNativeStatic.Attach( IntPtr window, SwapChainHandle_t swapChain ) => Current = window;
	void IGameWindowNativeStatic.Detach( IntPtr window ) { if ( Current == window ) Current = IntPtr.Zero; }
	void IGameWindowNativeStatic.SetRenderTarget( IntPtr window, SwapChainHandle_t swapChain ) => Current = window;

	public static IntPtr Current { get; private set; }
}

// Public for tests' run_csharp, which compiles against public API; the PNG is whole once it ends with its IEND chunk
public static class Capture
{
	internal static string Requested;

	public static void Next( string png ) => Volatile.Write( ref Requested, Path.GetFullPath( png ) );
}

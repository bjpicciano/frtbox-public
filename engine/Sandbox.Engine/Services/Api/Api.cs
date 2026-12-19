using Sandbox.UI;
using System.Threading;

namespace Sandbox;

internal static partial class Api
{
	public static Guid SessionId { get; private set; }

	internal static void Init()
	{
		InitializeOfflineServices();

		Activity.RunStarted();

		// Warm up session-wide service caches in the background. Disk copies (if any) get
		// applied first so the menu has data immediately even if the backend is slow/down.
		_ = Sandbox.Services.PackageType.LoadAsync();
	}

	internal static void Shutdown()
	{
		var timer = FastTimer.StartNew();

		Activity.ReportRun();
		Task.WaitAll( Events.Shutdown(), Stats.Shutdown(), Activity.Shutdown() );

		if ( timer.ElapsedSeconds > 0.5f )
		{
			Log.Info( $"Api Flush took {timer.ElapsedSeconds:0.00}s" );
		}
	}

	internal static object GetConfig()
	{
		return new
		{
			Editor = Application.IsEditor,
			ScreenWidth = Screen.Size.x,
			ScreenHeight = Screen.Size.y,
			Version = Application.Version,
			VersionDate = Application.VersionDate,
			VR = Application.IsVR,

			// Try to incldue any convars that could make a meaningful impact on performance

			FpsMax = ConVarSystem.GetInt( "fps_max", 0, true ),
			MSAA = Sandbox.Engine.Settings.RenderSettings.Instance.AntiAliasQuality.ToEngine(),
			VolumeFogDepth = ConVarSystem.GetInt( "volume_fog_depth", 0, true ),
			AoQuality = AmbientOcclusion.UserQuality,
			AoResolution = AmbientOcclusion.UserResolution,
			AoDenoisePasses = AmbientOcclusion.UserDenoisePasses,
			ManagedSceneRenderer = Rendering.ManagedSceneRendering.Enabled,
			Application.ExceptionCount,

			// Display mode, so presentation problems can be told apart by how the swapchain was set up
			Sandbox.Engine.Settings.RenderSettings.Instance.VSync,
			Sandbox.Engine.Settings.RenderSettings.Instance.Fullscreen,
			Sandbox.Engine.Settings.RenderSettings.Instance.Borderless
		};
	}
}

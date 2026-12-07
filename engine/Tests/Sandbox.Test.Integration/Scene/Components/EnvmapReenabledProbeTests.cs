using Sandbox.Rendering.Bridge;

namespace SceneTests.Components;

[TestClass]
public class EnvmapReenabledProbeTests
{
	static EnvmapProbe Probe( Scene scene, Vector3 position )
	{
		var go = scene.CreateObject();
		go.WorldPosition = position;
		var probe = go.Components.Create<EnvmapProbe>();
		probe.Mode = EnvmapProbe.EnvmapProbeMode.Baked;
		probe.Bounds = BBox.FromPositionAndSize( 0, 200 );
		probe.Dirty = true;
		return probe;
	}

	[TestMethod]
	public void AProbeEnabledAgainIsCapturedAsANewOne()
	{
		var scene = new Scene();
		using var sceneScope = scene.Push();

		var camera = scene.CreateObject().Components.Create<CameraComponent>();
		camera.FieldOfView = 90;
		camera.CustomSize = new Vector2( 800, 600 );

		var seen = Probe( scene, new Vector3( 1100, 0, 0 ) );
		seen.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
		var behind = Probe( scene, new Vector3( -2000, 0, 0 ) );
		var scheduler = new EnvmapScheduler( null );

		scheduler.MarkCaptured( seen );
		Assert.AreSame( behind, scheduler.Next( scene, camera ), "a first capture before a refresh" );

		var cubes = seen.CubesMade;
		seen.GameObject.Enabled = false;
		seen.GameObject.Enabled = true;
		seen.Dirty = true;
		Assert.IsTrue( seen.CubesMade > cubes, "enabled again, it made a new cube" );
		Assert.AreSame( seen, scheduler.Next( scene, camera ), "whose capture is a first one" );
	}
}

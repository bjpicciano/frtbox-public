using System.Collections.Generic;

namespace PhysicsTests;

[TestClass]
public class WorldTableTests
{
	const float Dt = 1.0f / 50.0f;

	// Box3D's table holds 1,024 worlds
	const int Scenes = 1100;

	static void Floor( Scene scene )
	{
		var floor = scene.CreateObject();
		floor.WorldPosition = new Vector3( 0, 0, -10 );
		var box = floor.Components.Create<BoxCollider>();
		box.Scale = new Vector3( 1000, 1000, 20 );
		box.Static = true;
	}

	[TestMethod]
	public void MoreLiveScenesThanBox3DHasWorldsAllSimulate()
	{
		var useFixedUpdate = ProjectSettings.Physics.UseFixedUpdate;
		ProjectSettings.Physics.UseFixedUpdate = false;
		var scenes = new List<Scene>();
		try
		{
			var first = new Scene();
			scenes.Add( first );
			Rigidbody body;
			using ( first.Push() )
			{
				Floor( first );
				var go = first.CreateObject();
				go.WorldPosition = new Vector3( 0, 0, 100 );
				body = go.Components.Create<Rigidbody>();
				go.Components.Create<BoxCollider>().Scale = new Vector3( 20 );
				for ( int i = 0; i < 100; i++ ) first.GameTick( Dt );
			}

			var rested = body.WorldPosition;
			Assert.AreEqual( 10, rested.z, 1, "the box rests on the floor" );

			for ( int i = 1; i < Scenes; i++ )
			{
				var scene = new Scene();
				scenes.Add( scene );
				using ( scene.Push() )
				{
					Floor( scene );
					Assert.IsTrue( scene.Trace.Ray( new Vector3( 0, 0, 50 ), new Vector3( 0, 0, -50 ) ).Run().Hit, $"scene {i} has no floor to hit" );
				}
			}

			using ( first.Push() )
			{
				var trace = first.Trace.Ray( new Vector3( 0, 0, 200 ), new Vector3( 0, 0, 5 ) ).Run();
				Assert.IsTrue( trace.Hit, "the first scene's box is gone" );
				Assert.AreEqual( 20, trace.HitPosition.z, 1 );

				for ( int i = 0; i < 25; i++ ) first.GameTick( Dt );
				Assert.IsTrue( body.WorldPosition.Distance( rested ) < 1, $"the box moved from {rested} to {body.WorldPosition}" );
			}
		}
		finally
		{
			ProjectSettings.Physics.UseFixedUpdate = useFixedUpdate;
			foreach ( var scene in scenes ) scene.Destroy();
		}
	}
}

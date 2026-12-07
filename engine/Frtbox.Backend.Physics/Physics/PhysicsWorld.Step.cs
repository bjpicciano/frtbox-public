using System.Diagnostics;
using Frtbox.Box3D;
using static Frtbox.Backend.Physics.Box3DRuntime;

namespace Frtbox.Backend.Physics;

partial class PhysicsWorld
{
	// As upstream's PhysicsWorld2d's MinSubSteps: Box3D's soft contacts are tuned for it, and with one substep resting contacts sag and stacks sink
	const int MinSubSteps = 4;

	readonly List<(PhysicsBody Body, bool FellAsleep)> active = [];
	readonly List<(PhysicsBody Body, Vector3 Force, Vector3 Torque)> stepForced = [];

	unsafe void Step( float dt, int substeps )
	{
		if ( IsDestroyed || !(dt > 0) ) return;

		var started = Stopwatch.GetTimestamp();
		Flush();
		var flushed = Stopwatch.GetTimestamp();

		long solving;
		Lock.EnterWriteLock();
		try
		{
			if ( IsDestroyed || !HasWorld ) return;
			active.Clear();

			// The forces applied since the last step are this step's; any applied while it runs are the next one's
			lock ( pendingSync )
			{
				stepForced.Clear();
				foreach ( var body in forced )
				{
					stepForced.Add( (body, body.PendingForce, body.PendingTorque) );
					body.PendingForce = default;
					body.PendingTorque = default;
				}
				forced.Clear();
			}

			foreach ( var (body, force, torque) in stepForced )
			{
				if ( !body.B3Created || body.Removed || !body.IsDynamic ) continue;
				if ( force != Vector3.Zero ) B3.b3Body_ApplyForceToCenter( body.B3Body, V( force ), true );
				if ( torque != Vector3.Zero ) B3.b3Body_ApplyTorque( body.B3Body, V( torque ), true );
			}

			stepForced.Clear();

			var solveStart = Stopwatch.GetTimestamp();
			B3.b3World_Step( Id, dt, Math.Max( substeps, MinSubSteps ) );
			solving = Stopwatch.GetTimestamp() - solveStart;

			// Contacts first: their speeds are the bodies' velocities from before the step, as native reported them
			BeginContacts();
			GatherContacts();
			ReadBack();
			EndContacts();
			UpdateTriggers();
			CheckJointBreaks();
		}
		finally
		{
			Lock.ExitWriteLock();
		}

		PhysicsStats.Record( Bodies.Count, substeps, flushed - started, solving, Stopwatch.GetTimestamp() - started );

		foreach ( var (body, fellAsleep) in active )
		{
			if ( body.Removed || body.IsFreed ) continue;
			Bindings.ManagedCall.PhysicsEngine.OnActive( body, body.Transform, body.LinearVelocity, body.AngularVelocity, fellAsleep, false );
		}

		active.Clear();
		DeliverJointBreaks();
	}

	// A value whose change is marked (set while the step ran) wins over the simulated one
	unsafe void ReadBack()
	{
		var moved = B3.b3World_GetBodyEvents( Id );

		lock ( pendingSync )
		{
			Interlocked.Increment( ref readBacks );
			try
			{
				for ( int i = 0; i < moved.moveCount; i++ )
				{
					ref var e = ref moved.moveEvents[i];
					var body = BodyAt( e.userData );
					if ( body is null || body.Removed ) continue;

					var changes = body.Changes;
					if ( (changes & BodyChange.Transform) == 0 )
					{
						body.Position = V( e.transform.p );
						body.Rotation = Q( e.transform.q ).Normal;
					}

					if ( (changes & BodyChange.Velocity) == 0 )
					{
						body.LinearVelocity = V( B3.b3Body_GetLinearVelocity( e.bodyId ) );
						body.AngularVelocity = V( B3.b3Body_GetAngularVelocity( e.bodyId ) );
					}

					var fellAsleep = e.fellAsleep && !body.Sleeping;
					if ( (changes & BodyChange.Sleep) == 0 ) body.Sleeping = e.fellAsleep;
					active.Add( (body, fellAsleep) );
				}
			}
			finally
			{
				Interlocked.Increment( ref readBacks );
			}
		}
	}

	int readBacks;

	// Two per step: odd while one runs
	internal int ReadBacks => Volatile.Read( ref readBacks );
}

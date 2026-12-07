using System.Linq;
using Frtbox.Box3D;

namespace Frtbox.Backend.Physics;

internal sealed partial class PhysicsWorld : NativeObject, IIPhysicsWorld
{
	protected override string ManagedHandleType => "PhysicsWorld";

	internal readonly WorldLock Lock = new();

	internal readonly List<PhysicsBody> Bodies = [];
	internal readonly CollisionFilter Filter = new();

	readonly object pendingSync = new();

	// Lock order: Lock, then StateLock, then Box3D's world table; held only for field copies
	internal object StateLock => pendingSync;
	// In the order they changed, so Box3D sees the same calls in the same order for the same inputs (its results depend
	// on the order bodies and shapes were added)
	List<PhysicsBody> pending = [];
	List<PhysicsBody> flushing = [];
	HashSet<PhysicsBody> forced = [];
	readonly List<PhysicsShape> releasedShapes = [];
	readonly List<PhysicsBody> removedBodies = [];
	volatile bool hasPending = true;

	internal Vector3 Gravity = new( 0, 0, -800 );
	internal bool SleepingEnabled = true;
	PhysicsSimulationMode simulation;
	PhysicsBody referenceBody;
	internal float MaximumLinearSpeed;
	bool worldChanged = true;

	internal b3WorldId Id;

	public PhysicsWorld()
	{
		PhysicsSystem.Register( this );
	}

	internal bool HasWorld => Id.index1 != 0;

	internal bool IsDestroyed { get; private set; }

	internal readonly HashSet<PhysAggregateInstance> Aggregates = [];

	internal PhysicsBody[] BodiesSnapshot()
	{
		Lock.EnterReadLock();
		try { return [.. Bodies]; }
		finally { Lock.ExitReadLock(); }
	}

	internal int Flushes;

	internal void WithWriteLock( Action action )
	{
		Lock.EnterWriteLock();
		try { action(); }
		finally { Lock.ExitWriteLock(); }
	}

	internal void MarkDirty( PhysicsBody body )
	{
		lock ( pendingSync )
		{
			if ( body.QueuedForFlush ) return;
			body.QueuedForFlush = true;
			pending.Add( body );
		}
		hasPending = true;
	}

	internal void MarkForced( PhysicsBody body )
	{
		lock ( pendingSync ) forced.Add( body );
	}

	internal void ReleaseNativeShape( PhysicsShape shape )
	{
		lock ( pendingSync )
		{
			if ( IsDestroyed ) return;
			releasedShapes.Add( shape );
		}
		hasPending = true;
	}

	internal void ShapeRemoved( PhysicsShape shape )
	{
		ForgetShape( shape );
		ReleaseNativeShape( shape );
	}

	internal void BodyFreed( PhysicsBody body ) => RemoveBody( body, false );

	readonly List<PhysicsBody> movers = [];
	volatile bool moversStale = true;

	internal void MoversChanged() => moversStale = true;

	internal List<PhysicsBody> Movers
	{
		get
		{
			if ( moversStale )
			{
				moversStale = false;
				movers.Clear();
				foreach ( var body in Bodies )
					if ( body.Type != PhysicsBodyType.Static ) movers.Add( body );
			}

			return movers;
		}
	}

	PhysicsBody CreateBody()
	{
		var body = new PhysicsBody( this );
		WithWriteLock( () => Bodies.Add( body ) );
		MoversChanged();
		MarkDirty( body );
		return body;
	}

	void RemoveBody( PhysicsBody body, bool free )
	{
		if ( body.World != this || body.Removed ) return;

		foreach ( var joint in JointsOf( body ) ) RemoveJoint( joint );

		WithWriteLock( () =>
		{
			body.Removed = true;
			Bodies.Remove( body );
		} );
		MoversChanged();

		ForgetBody( body );
		lock ( pendingSync )
		{
			if ( body.QueuedForFlush ) pending.Remove( body );
			body.QueuedForFlush = false;
			forced.Remove( body );
			removedBodies.Add( body );
		}
		hasPending = true;

		if ( body == referenceBody ) referenceBody = null;
		body.Aggregate?.BodyRemoved( body );

		if ( free )
		{
			foreach ( var shape in body.Shapes ) shape.Free();
			body.Free();
		}
	}

	// The whole flush, taking the pending changes included, holds the write lock, so two flushes run one after the other
	void Flush()
	{
		Volatile.Write( ref lastUsed, Environment.TickCount64 );
		if ( !hasPending && !worldChanged && !Filter.Changed ) return;

		var started = System.Diagnostics.Stopwatch.GetTimestamp();
		Lock.EnterWriteLock();
		try
		{
			if ( IsDestroyed ) return;
			if ( !HasWorld && !CreateWorld() ) return;

			var bodies = flushing;
			PhysicsShape[] released;
			PhysicsBody[] removed;
			lock ( pendingSync )
			{
				hasPending = false;
				flushing = pending;
				pending = bodies;
				bodies = flushing;
				foreach ( var body in bodies ) body.QueuedForFlush = false;
				released = releasedShapes.Count > 0 ? [.. releasedShapes] : [];
				releasedShapes.Clear();
				removed = removedBodies.Count > 0 ? [.. removedBodies] : [];
				removedBodies.Clear();
			}

			Flushes++;

			// Joints go before the bodies they hold; shapes taken off a body before the body (destroying a body destroys
			// every Box3D shape still on it)
			FreeRemovedJoints();
			foreach ( var shape in released ) DestroyShape( shape );
			foreach ( var body in removed ) body.DestroyNative( this );

			var everyBody = false;
			if ( Filter.Update( Bodies, bodies ) )
			{
				foreach ( var body in Bodies ) body.AddChanges( BodyChange.Filter );
				everyBody = true;
			}

			if ( worldChanged ) ApplyWorldSettings();

			foreach ( var body in everyBody ? Bodies : bodies )
			{
				if ( body.Removed || body.World != this ) continue;
				body.Sync( this );
			}

			SyncJoints();
			bodies.Clear();
		}
		finally
		{
			Lock.ExitWriteLock();
			PhysicsStats.Flushed( System.Diagnostics.Stopwatch.GetTimestamp() - started );
		}
	}

	internal void FlushFromAnyThread()
	{
		Volatile.Write( ref lastUsed, Environment.TickCount64 );
		if ( !hasPending && !worldChanged && !Filter.Changed ) return;
		if ( Lock.IsReadLockHeld && !Lock.IsWriteLockHeld ) return;
		Flush();
	}

	unsafe bool CreateWorld()
	{
		if ( HasWorld ) return true;
		if ( IsDestroyed || !Box3DRuntime.Ensure() ) return false;
		var def = B3.b3DefaultWorldDef();
		def.gravity = Box3DRuntime.V( Gravity );
		def.enableSleep = SleepingEnabled;
		if ( MaximumLinearSpeed > 0 ) def.maximumLinearSpeed = MaximumLinearSpeed;
		Box3DRuntime.UseWorkers( ref def );
		DebugDraw.Describe( ref def );
		lock ( WorldTable ) Id = B3.b3CreateWorld( &def );
		if ( !HasWorld && ParkAnother() ) lock ( WorldTable ) Id = B3.b3CreateWorld( &def );
		worldChanged = true;
		if ( !HasWorld && Interlocked.Exchange( ref worldLimitLogged, 1 ) == 0 )
			Runtime.Log( "Physics: Box3D has no room for another world (B3_MAX_WORLDS) and none could give its place; worlds past it simulate nothing until others are deleted" );
		return HasWorld;
	}

	static int worldLimitLogged;

	long lastUsed = Environment.TickCount64;

	// Box3D's table is full: a scene that was dropped without Destroy keeps its world for good, as upstream's native one did, where no table ran out
	bool ParkAnother()
	{
		foreach ( var world in PhysicsSystem.Worlds.Where( x => x != this && x.HasWorld ).OrderBy( x => Volatile.Read( ref x.lastUsed ) ) )
		{
			if ( !world.Lock.TryEnterWriteLock() ) continue;
			try
			{
				if ( world.Park() ) return true;
			}
			finally { world.Lock.ExitWriteLock(); }
		}

		return false;
	}

	// Gives up the Box3D world and keeps everything else: the next flush builds it again from the bodies, shapes and joints, whose state is all here
	bool Park()
	{
		if ( IsDestroyed || !HasWorld ) return false;

		lock ( WorldTable ) B3.b3DestroyWorld( Id );
		Id = default;
		groundBody = default;
		worldChanged = true;

		lock ( pendingSync )
		{
			foreach ( var body in Bodies )
			{
				body.ForgetNative();
				if ( body.QueuedForFlush ) continue;
				body.QueuedForFlush = true;
				pending.Add( body );
			}

			foreach ( var body in removedBodies ) body.ForgetNative();
			foreach ( var shape in releasedShapes ) shape.ForgetNative();

			foreach ( var joint in Joints )
			{
				joint.ForgetNative();
				if ( !dirtyJoints.Contains( joint ) ) dirtyJoints.Add( joint );
			}

			foreach ( var joint in freedJoints ) joint.ForgetNative();
			hasPending = true;
		}

		Reset( bodySlots, freeBodySlots );
		Reset( shapeSlots, freeShapeSlots );
		Reset( jointSlots, freeJointSlots );
		Sensors.Clear();
		return true;
	}

	static void Reset<T>( List<T> list, Stack<int> free ) where T : class
	{
		list.Clear();
		list.Add( null );
		free.Clear();
	}

	// Box3D claims and frees a world-table slot without a lock, and worlds are created on job threads when scenes step in parallel
	static readonly object WorldTable = new();

	void ApplyWorldSettings()
	{
		worldChanged = false;
		B3.b3World_SetGravity( Id, Box3DRuntime.V( Gravity ) );
		B3.b3World_EnableSleeping( Id, SleepingEnabled );
		if ( MaximumLinearSpeed > 0 ) B3.b3World_SetMaximumLinearSpeed( Id, MaximumLinearSpeed );
	}

	readonly List<PhysicsShape> shapeSlots = [null];
	readonly Stack<int> freeShapeSlots = new();
	readonly List<PhysicsBody> bodySlots = [null];
	readonly Stack<int> freeBodySlots = new();

	internal int TakeSlot( PhysicsBody body ) => Take( bodySlots, freeBodySlots, body );
	internal int TakeSlot( PhysicsShape shape ) => Take( shapeSlots, freeShapeSlots, shape );
	internal void FreeBodySlot( int slot ) => Free( bodySlots, freeBodySlots, slot );
	internal void FreeShapeSlot( int slot ) => Free( shapeSlots, freeShapeSlots, slot );

	static int Take<T>( List<T> list, Stack<int> free, T item ) where T : class
	{
		if ( free.TryPop( out var slot ) )
		{
			list[slot] = item;
			return slot;
		}

		list.Add( item );
		return list.Count - 1;
	}

	static void Free<T>( List<T> list, Stack<int> free, int slot ) where T : class
	{
		if ( slot <= 0 || slot >= list.Count || list[slot] is null ) return;
		list[slot] = null;
		free.Push( slot );
	}

	internal unsafe PhysicsShape ShapeOf( b3ShapeId id )
	{
		var slot = (nint)B3.b3Shape_GetUserData( id );
		return (ulong)slot < (ulong)shapeSlots.Count ? shapeSlots[(int)slot] : null;
	}

	internal unsafe PhysicsBody BodyAt( void* userData )
	{
		var slot = (nint)userData;
		return (ulong)slot < (ulong)bodySlots.Count ? bodySlots[(int)slot] : null;
	}

	internal void DestroyShape( PhysicsShape shape )
	{
		if ( !shape.B3Created ) return;
		FreeShapeSlot( shape.B3Slot );
		Sensors.Remove( shape );
		if ( HasWorld && B3.b3Shape_IsValid( shape.B3Shape ) ) B3.b3DestroyShape( shape.B3Shape, false );
		shape.ForgetNative();
	}

	// Box3D's world takes its bodies, shapes and joints with it; the objects are freed after the lock is let go, since freeing tells managed code
	void Destroy()
	{
		if ( IsDestroyed ) return;

		PhysicsBody[] bodies;
		PhysicsJoint[] joints;
		PhysicsShape[] released;
		PhysicsBody[] removed;
		Lock.EnterWriteLock();
		try
		{
			if ( IsDestroyed ) return;
			IsDestroyed = true;

			lock ( pendingSync )
			{
				joints = [.. Joints];
				Joints.Clear();
				dirtyJoints.Clear();
				freedJoints.Clear();
				pending.Clear();
				flushing.Clear();
				forced.Clear();
				released = [.. releasedShapes];
				removed = [.. removedBodies];
				releasedShapes.Clear();
				removedBodies.Clear();
				hasPending = false;
			}

			bodies = [.. Bodies];
			Bodies.Clear();
			MoversChanged();
			touching.Clear();
			triggers.Clear();
			Sensors.Clear();
			referenceBody = null;

			if ( HasWorld ) lock ( WorldTable ) B3.b3DestroyWorld( Id );
			Id = default;
			lock ( pendingSync )
			{
				foreach ( var body in bodies )
				{
					body.Removed = true;
					body.QueuedForFlush = false;
					body.ForgetNative();
				}

				foreach ( var body in removed ) body.ForgetNative();
				foreach ( var shape in released ) shape.ForgetNative();
			}

			foreach ( var joint in joints )
			{
				joint.Removed = true;
				joint.ForgetNative();
			}
		}
		finally { Lock.ExitWriteLock(); }

		foreach ( var joint in joints ) joint.Free();
		foreach ( var body in bodies )
		{
			body.Aggregate?.BodyRemoved( body );
			foreach ( var shape in body.Shapes ) shape.Free();
			body.Free();
		}

		// Its groups go with it, as native's did: a PhysicsGroup of a deleted world is no longer valid
		PhysAggregateInstance[] groups;
		lock ( Aggregates ) { groups = [.. Aggregates]; Aggregates.Clear(); }
		foreach ( var group in groups ) group.Free();

		PhysicsSystem.Unregister( this );
	}

	protected override void OnFree()
	{
		Destroy();
		base.OnFree();
	}

	IIPhysicsBody IIPhysicsWorld.AddBody() => CreateBody();

	IIPhysicsBody IIPhysicsWorld.AddBody( PhysicsBodySettings settings )
	{
		var body = CreateBody();
		body.ApplyCreationSettings( settings );
		return body;
	}

	void IIPhysicsWorld.RemoveBody( IIPhysicsBody pBody )
	{
		if ( pBody is PhysicsBody body ) RemoveBody( body, true );
	}

	IIPhysicsBody IIPhysicsWorld.GetWorldReferenceBody() => referenceBody;

	void IIPhysicsWorld.SetWorldReferenceBody( IIPhysicsBody pBody ) => referenceBody = pBody as PhysicsBody;

	void IIPhysicsWorld.SetGravity( Vector3 gravity )
	{
		if ( Gravity == gravity ) return;
		Gravity = gravity;
		worldChanged = true;
	}

	Vector3 IIPhysicsWorld.GetGravity() => Gravity;

	void IIPhysicsWorld.SetSimulation( PhysicsSimulationMode mode ) => simulation = mode;
	PhysicsSimulationMode IIPhysicsWorld.GetSimulation() => simulation;

	void IIPhysicsWorld.EnableSleeping()
	{
		if ( SleepingEnabled ) return;
		SleepingEnabled = true;
		worldChanged = true;
	}

	void IIPhysicsWorld.DisableSleeping()
	{
		if ( !SleepingEnabled ) return;
		SleepingEnabled = false;
		foreach ( var body in BodiesSnapshot() ) body.WakeForChange();
		worldChanged = true;
	}

	bool IIPhysicsWorld.IsSleepingEnabled() => SleepingEnabled;

	void IIPhysicsWorld.SetMaximumLinearSpeed( float flSpeed )
	{
		if ( !(flSpeed > 0) || MaximumLinearSpeed == flSpeed ) return;
		MaximumLinearSpeed = flSpeed;
		worldChanged = true;
	}

	void IIPhysicsWorld.SetCollisionRulesFromJson( string rules ) => Filter.SetRules( rules );

	void IIPhysicsWorld.StepSimulation( float flTimestep, int nNumSteps ) => Step( flTimestep, Math.Max( 1, nNumSteps ) );

	void IIPhysicsWorld.ProcessIntersections( IntPtr f ) => DeliverEvents( f );

	IIPhysicsWorld IIPhysicsWorld.ManagedObject() => this;

	void IIPhysicsWorld.DestroyAggregateInstance( IIPhysAggregateInstance pAggregate )
	{
		if ( pAggregate is not PhysAggregateInstance aggregate || aggregate.World != this ) return;
		// Copies: removing a joint or body takes it out of the group's own lists
		foreach ( var joint in aggregate.Joints.ToArray() ) RemoveJoint( joint );
		foreach ( var body in aggregate.Bodies.ToArray() )
			if ( body is not null ) RemoveBody( body, true );
		lock ( Aggregates ) Aggregates.Remove( aggregate );
		aggregate.Free();
	}

	IIPhysAggregateInstance IIPhysicsWorld.CreateAggregateInstance( string resourceName, Transform tmStart, ulong nGSNHandle, PhysicsMotionType nMotionType )
	{
		// Physics resources by name come from the resource system, which is not built yet
		Unsupported( "aggregates by resource name" );
		return null;
	}

	IIPhysAggregateInstance IIPhysicsWorld.CreateAggregateInstance( IIModel model, Transform tmStart, ulong nGSNHandle, PhysicsMotionType nMotionType )
	{
		if ( model is not IAggregateSource { Physics: { } physics } || physics.Parts.Count == 0 ) return null;
		return PhysicsAggregateBuilder.Build( this, physics, tmStart, nMotionType );
	}

	void IIPhysicsWorld.Draw( IntPtr debugDrawFcn ) => DebugDraw.Draw( this, debugDrawFcn );
}

using Frtbox.Box3D;
using static Frtbox.Backend.Physics.Box3DRuntime;
using Notification = Sandbox.PhysicsWorld3d.VPhysIntersectionNotification_t;
using Reason = Sandbox.PhysicsWorld3d.IntersectionEventType_t;

namespace Frtbox.Backend.Physics;

// Pairs are kept by shape, not by Box3D's ids, so a body whose shapes are rebuilt keeps its pairs
partial class PhysicsWorld
{
	internal readonly struct ShapePair( PhysicsShape a, PhysicsShape b ) : IEquatable<ShapePair>
	{
		public readonly PhysicsShape A = a, B = b;
		public bool Equals( ShapePair o ) => ReferenceEquals( A, o.A ) && ReferenceEquals( B, o.B );
		public override bool Equals( object obj ) => obj is ShapePair p && Equals( p );
		public override int GetHashCode() => HashCode.Combine( A, B );

		public static ShapePair Of( PhysicsShape self, PhysicsShape other )
		{
			var selfStatic = self.Body.Type == PhysicsBodyType.Static;
			var otherStatic = other.Body.Type == PhysicsBodyType.Static;
			if ( selfStatic != otherStatic ) return selfStatic ? new( other, self ) : new( self, other );
			return self.Handle.ToInt64() <= other.Handle.ToInt64() ? new( self, other ) : new( other, self );
		}
	}

	internal struct Touch
	{
		public Vector3 Point;
		public Vector3 Normal;
		public Vector3 RelativeVelocity;
		public float Impulse;
		public int Substep;
		public PhysicsBody ReportedBy;
	}

	int substep;

	Dictionary<ShapePair, Touch> touching = [];
	Dictionary<ShapePair, Touch> stepTouches = [];
	HashSet<ShapePair> triggers = [];
	HashSet<ShapePair> stepTriggers = [];
	readonly List<Notification> events = [];
	Notification[] eventBuffer = [];

	internal readonly HashSet<PhysicsShape> Sensors = [];

	b3ContactData[] contactBuffer = new b3ContactData[64];
	b3ShapeId[] visitorBuffer = new b3ShapeId[64];

	void BeginContacts() => stepTouches.Clear();

	unsafe void GatherContacts()
	{
		substep++;
		foreach ( var body in Movers )
		{
			// A sleeping body keeps its last contacts; its pairs are kept as they are (see EndContacts)
			if ( !body.B3Created || body.Type == PhysicsBodyType.Static || !body.Enabled ) continue;
			if ( !B3.b3Body_IsAwake( body.B3Body ) ) continue;

			var capacity = B3.b3Body_GetContactCapacity( body.B3Body );
			if ( capacity <= 0 ) continue;
			if ( contactBuffer.Length < capacity ) contactBuffer = new b3ContactData[Math.Max( capacity, contactBuffer.Length * 2 )];

			fixed ( b3ContactData* contacts = contactBuffer )
			{
				var count = B3.b3Body_GetContactData( body.B3Body, contacts, capacity );
				for ( int i = 0; i < count; i++ )
				{
					ref var c = ref contacts[i];
					if ( c.manifoldCount <= 0 ) continue;
					var a = ShapeOf( c.shapeIdA );
					var b = ShapeOf( c.shapeIdB );
					if ( a is null || b is null ) continue;

					var pair = ShapePair.Of( a, b );
					ref var touch = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault( stepTouches, pair, out var exists );
					// Both bodies of a pair report it: once per step
					if ( exists && touch.Substep == substep ) continue;

					// Box3D's normal points from its shape A to its shape B; ours from the pair's A to its B
					var normal = V( c.manifolds[0].normal );
					if ( !ReferenceEquals( pair.A, a ) ) normal = -normal;

					var bodyA = B3.b3Shape_GetBody( c.shapeIdA );
					var centre = T( B3.b3Body_GetTransform( bodyA ) ).PointToWorld( V( B3.b3Body_GetLocalCenter( bodyA ) ) );
					var point = centre;
					var impulse = 0f;
					var points = 0;
					for ( int m = 0; m < c.manifoldCount; m++ )
					{
						ref var manifold = ref c.manifolds[m];
						for ( int k = 0; k < manifold.pointCount; k++ )
						{
							ref var mp = ref manifold.points[k];
							if ( points++ == 0 ) point = centre + V( mp.anchorA );
							impulse += mp.totalNormalImpulse;
						}
					}

					touch.Substep = substep;
					touch.ReportedBy = body;
					touch.Point = point;
					touch.Normal = normal;
					// The approach speed, as native reports it: the velocities from before the step (read back after this)
					touch.RelativeVelocity = pair.A.Body.VelocityAt( point ) - pair.B.Body.VelocityAt( point );
					touch.Impulse = impulse;
				}
			}
		}
	}

	void EndContacts()
	{
		foreach ( var (pair, touch) in stepTouches )
		{
			if ( touching.ContainsKey( pair ) )
			{
				if ( pair.A.HasTouchPersists || pair.B.HasTouchPersists ) AddEvent( Reason.TouchPersists, pair, touch );
			}
			else if ( pair.A.HasTouchEvents || pair.B.HasTouchEvents )
			{
				AddEvent( Reason.TouchBegin, pair, touch );
			}
		}

		foreach ( var (pair, touch) in touching )
		{
			if ( stepTouches.ContainsKey( pair ) ) continue;
			if ( Asleep( pair.A.Body ) && Asleep( pair.B.Body ) )
			{
				// Sleeping bodies report no contacts but keep touching
				stepTouches[pair] = touch;
				continue;
			}

			if ( pair.A.HasTouchEvents || pair.B.HasTouchEvents ) AddEvent( Reason.TouchEnd, pair, touch );
		}

		(touching, stepTouches) = (stepTouches, touching);
		stepTouches.Clear();
	}

	// Box3D's sensors see every shape that is not a sensor; two static bodies never trigger
	unsafe void UpdateTriggers()
	{
		if ( Sensors.Count == 0 && triggers.Count == 0 ) return;
		stepTriggers.Clear();
		foreach ( var trigger in Sensors )
		{
			if ( !trigger.B3Created || !trigger.Trigger ) continue;
			var capacity = B3.b3Shape_GetSensorCapacity( trigger.B3Shape );
			if ( capacity <= 0 ) continue;
			if ( visitorBuffer.Length < capacity ) visitorBuffer = new b3ShapeId[Math.Max( capacity, visitorBuffer.Length * 2 )];
			fixed ( b3ShapeId* visitors = visitorBuffer )
			{
				var count = B3.b3Shape_GetSensorData( trigger.B3Shape, visitors, capacity );
				for ( int i = 0; i < count; i++ )
				{
					if ( !B3.b3Shape_IsValid( visitors[i] ) ) continue;
					var other = ShapeOf( visitors[i] );
					if ( other is null || other.Body is null ) continue;
					if ( trigger.Body.Type == PhysicsBodyType.Static && other.Body.Type == PhysicsBodyType.Static ) continue;
					var pair = new ShapePair( trigger, other );
					stepTriggers.Add( pair );
					if ( !triggers.Contains( pair ) ) AddEvent( Reason.TriggerBegin, pair, default );
				}
			}
		}

		foreach ( var pair in triggers )
			if ( !stepTriggers.Contains( pair ) ) AddEvent( Reason.TriggerEnd, pair, default );

		(triggers, stepTriggers) = (stepTriggers, triggers);
		stepTriggers.Clear();
	}

	static bool Asleep( PhysicsBody body ) => body.Type == PhysicsBodyType.Static || body.Sleeping || body.Removed;

	void AddEvent( Reason reason, in ShapePair pair, in Touch touch )
	{
		var n = new Notification
		{
			Reason = reason,
			Left = Side( pair.A, touch.Point ),
			Right = Side( pair.B, touch.Point ),
			ContactPoint = touch.Point,
			ContactSpeed = touch.RelativeVelocity,
			SurfaceNormal = touch.Normal,
			ContactNormalSpeed = Vector3.Dot( touch.RelativeVelocity, touch.Normal ),
			Impulse = touch.Impulse,
		};
		lock ( events ) events.Add( n );
	}

	static Notification.Side Side( PhysicsShape shape, Vector3 point ) => new()
	{
		Shape = shape.Handle,
		Body = shape.Body.Handle,
		SurfaceIndex = SurfaceAt( shape, point ),
		ShapeManagedIndex = shape.ManagedHandle,
		BodyManagedIndex = shape.Body.ManagedHandle,
	};

	static int SurfaceAt( PhysicsShape shape, Vector3 worldPoint )
	{
		if ( shape.Kind == ShapeKind.HeightField && shape.HeightField is { } field )
		{
			var local = shape.Local.PointToLocal( shape.Body.Transform.PointToLocal( worldPoint ) );
			if ( field.CellAt( local, out var s, out var f ) ) return shape.SurfaceOfMaterial( field.CellMaterial( s, f ) );
		}

		return shape.SurfaceIndex;
	}

	unsafe void DeliverEvents( IntPtr callback )
	{
		int count;
		lock ( events )
		{
			count = events.Count;
			if ( count == 0 ) return;
			if ( eventBuffer.Length < count ) eventBuffer = new Notification[Math.Max( count, eventBuffer.Length * 2 )];
			events.CopyTo( eventBuffer );
			events.Clear();
		}

		if ( callback == IntPtr.Zero ) return;
		fixed ( Notification* p = eventBuffer )
		{
			((delegate* unmanaged< Notification*, int, void >)callback)( p, count );
		}
	}

	internal void EndPairsOf( PhysicsBody body )
	{
		List<ShapePair> ended = null;
		foreach ( var (pair, touch) in touching )
		{
			if ( pair.A.Body != body && pair.B.Body != body ) continue;
			(ended ??= []).Add( pair );
			if ( pair.A.HasTouchEvents || pair.B.HasTouchEvents ) AddEvent( Reason.TouchEnd, pair, touch );
		}
		if ( ended is not null ) foreach ( var p in ended ) touching.Remove( p );

		ended = null;
		foreach ( var pair in triggers )
		{
			if ( pair.A.Body != body && pair.B.Body != body ) continue;
			(ended ??= []).Add( pair );
			AddEvent( Reason.TriggerEnd, pair, default );
		}
		if ( ended is not null ) foreach ( var p in ended ) triggers.Remove( p );
	}

	void ForgetShape( PhysicsShape shape )
	{
		Lock.EnterWriteLock();
		try
		{
			RemovePairs( touching, shape );
			triggers.RemoveWhere( p => ReferenceEquals( p.A, shape ) || ReferenceEquals( p.B, shape ) );
		}
		finally { Lock.ExitWriteLock(); }
	}

	void ForgetBody( PhysicsBody body )
	{
		foreach ( var shape in body.Shapes ) ForgetShape( shape );
	}

	static void RemovePairs( Dictionary<ShapePair, Touch> pairs, PhysicsShape shape )
	{
		List<ShapePair> remove = null;
		foreach ( var pair in pairs.Keys )
			if ( ReferenceEquals( pair.A, shape ) || ReferenceEquals( pair.B, shape ) ) (remove ??= []).Add( pair );
		if ( remove is not null ) foreach ( var p in remove ) pairs.Remove( p );
	}

	internal bool IsTouching( PhysicsShape a, PhysicsShape b, bool triggersOnly )
	{
		Lock.EnterReadLock();
		try
		{
			if ( triggersOnly ) return triggers.Contains( new ShapePair( a, b ) ) || triggers.Contains( new ShapePair( b, a ) );
			return touching.ContainsKey( ShapePair.Of( a, b ) );
		}
		finally { Lock.ExitReadLock(); }
	}

	internal bool IsTouching( PhysicsBody a, PhysicsBody b, bool triggersOnly )
	{
		Lock.EnterReadLock();
		try
		{
			if ( triggersOnly )
			{
				foreach ( var p in triggers )
					if ( (p.A.Body == a && p.B.Body == b) || (p.A.Body == b && p.B.Body == a) ) return true;
				return false;
			}

			foreach ( var p in touching.Keys )
				if ( (p.A.Body == a && p.B.Body == b) || (p.A.Body == b && p.B.Body == a) ) return true;
			return false;
		}
		finally { Lock.ExitReadLock(); }
	}

	internal bool IsTouching( PhysicsBody a, PhysicsShape b, bool triggersOnly )
	{
		Lock.EnterReadLock();
		try
		{
			if ( triggersOnly )
			{
				foreach ( var p in triggers )
					if ( (p.A.Body == a && p.B == b) || (p.A == b && p.B.Body == a) ) return true;
				return false;
			}

			foreach ( var p in touching.Keys )
				if ( (p.A.Body == a && p.B == b) || (p.A == b && p.B.Body == a) ) return true;
			return false;
		}
		finally { Lock.ExitReadLock(); }
	}

	internal unsafe int ScrapeContacts( PhysicsBody body, IntPtr buffer, int maxCount )
	{
		if ( buffer == IntPtr.Zero || maxCount <= 0 ) return 0;
		var output = (Sandbox.PhysicsBody3d.ScrapeContact*)buffer;
		int written = 0;
		Lock.EnterReadLock();
		try
		{
			foreach ( var (pair, touch) in touching )
			{
				if ( written >= maxCount ) break;
				PhysicsShape self, other;
				if ( pair.A.Body == body ) { self = pair.A; other = pair.B; }
				else if ( pair.B.Body == body ) { self = pair.B; other = pair.A; }
				else continue;

				var tangential = touch.RelativeVelocity - touch.Normal * Vector3.Dot( touch.RelativeVelocity, touch.Normal );
				if ( tangential.LengthSquared < 1 ) continue;

				output[written++] = new Sandbox.PhysicsBody3d.ScrapeContact
				{
					OtherBodyIndex = other.Body.ManagedHandle,
					Point = touch.Point,
					Normal = ReferenceEquals( self, pair.A ) ? touch.Normal : -touch.Normal,
					FrictionForce = touch.Impulse * MathF.Max( self.EffectiveFriction, other.EffectiveFriction ),
					SelfSurfaceIndex = SurfaceAt( self, touch.Point ),
					OtherSurfaceIndex = SurfaceAt( other, touch.Point ),
					// Each shape's conveyor velocity is in its body's space
					SurfaceVelocity = self.Body.Rotation * self.LocalVelocity - other.Body.Rotation * other.LocalVelocity,
				};
			}
		}
		finally { Lock.ExitReadLock(); }

		return written;
	}
}

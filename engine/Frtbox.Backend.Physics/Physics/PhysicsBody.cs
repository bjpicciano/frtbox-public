using NVector3 = System.Numerics.Vector3;

namespace Frtbox.Backend.Physics;

[Flags]
internal enum BodyChange : uint
{
	None = 0,
	Shapes = 1 << 0,
	Mode = 1 << 1,
	Transform = 1 << 2,
	Velocity = 1 << 3,
	Mass = 1 << 4,
	Damping = 1 << 5,
	Filter = 1 << 6,
	Locks = 1 << 7,
	Sleep = 1 << 8,
	Space = 1 << 9,
	Ccd = 1 << 10,
	Surfaces = 1 << 11,
	All = 0xffffffff,
}

internal sealed partial class PhysicsBody : NativeObject, IIPhysicsBody
{
	protected override string ManagedHandleType => "PhysicsBody";

	internal PhysicsWorld World;
	internal readonly List<PhysicsShape> Shapes = [];

	internal PhysicsBodyType Type
	{
		get => type;
		set
		{
			if ( type == value ) return;
			type = value;
			World?.MoversChanged();
		}
	}

	PhysicsBodyType type = PhysicsBodyType.Static;
	internal bool Enabled = true;
	internal Vector3 Position;
	internal Rotation Rotation = Rotation.Identity;
	internal Vector3 LinearVelocity;
	internal Vector3 AngularVelocity;
	internal bool GravityEnabled = true;
	internal float GravityScale = 1;
	internal float LinearDamping;
	internal float AngularDamping;
	internal float SleepThreshold = 2;
	internal bool AutoSleep = true;
	internal bool Sleeping;
	internal bool Bullet;
	internal bool ContactRecycling = true;

	// Locks: translation along world x, y, z; rotation about world x (roll), y (pitch), z (yaw)
	internal bool LockX, LockY, LockZ, LockRoll, LockPitch, LockYaw;

	MassProperties shapeMass;
	bool massDirty = true;
	bool massDeferred;
	internal float MassOverride;
	internal bool OverrideMassCenter;
	internal Vector3 MassCenterOverride;
	internal bool InertiaOverride;
	internal Vector3 InertiaOverrideMoments;
	internal Rotation InertiaOverrideAxes = Rotation.Identity;
	internal float InertiaScale = 1;

	internal Vector3 PendingForce;
	internal Vector3 PendingTorque;

	internal PhysAggregateInstance Aggregate;
	internal int AggregateIndex = -1;

	// Any thread sets these while a flush takes them and a read-back checks them, so every access is one atomic operation
	uint changes = (uint)BodyChange.All;

	internal BodyChange Changes => (BodyChange)Volatile.Read( ref changes );

	internal BodyChange TakeChanges() => (BodyChange)Interlocked.Exchange( ref changes, 0 );

	internal void AddChanges( BodyChange change ) => Interlocked.Or( ref changes, (uint)change );

	internal bool Removed;

	internal bool QueuedForFlush;

	public PhysicsBody( PhysicsWorld world )
	{
		World = world;
	}

	internal Transform Transform => new( Position, Rotation );

	internal static bool Finite( Vector3 v ) => float.IsFinite( v.x ) && float.IsFinite( v.y ) && float.IsFinite( v.z );

	internal void Change( BodyChange change )
	{
		AddChanges( change );
		World?.MarkDirty( this );
	}

	// A read-back's check of the flag and its write of the simulated value aren't one step with this: when one overlapped, the value is written again after it
	internal void SetState( BodyChange change, Vector3? position = null, Rotation? rotation = null, Vector3? linear = null, Vector3? angular = null, bool? sleeping = null )
	{
		var world = World;
		var started = world?.ReadBacks ?? 0;
		Assign( position, rotation, linear, angular, sleeping );
		Change( change );
		if ( world is null ) return;

		var now = world.ReadBacks;
		if ( now == started && (now & 1) == 0 ) return;
		lock ( world.StateLock )
		{
			Assign( position, rotation, linear, angular, sleeping );
			Change( change );
		}
	}

	void Assign( Vector3? position, Rotation? rotation, Vector3? linear, Vector3? angular, bool? sleeping )
	{
		if ( position is { } p ) Position = p;
		if ( rotation is { } r ) Rotation = r;
		if ( linear is { } v ) LinearVelocity = v;
		if ( angular is { } w ) AngularVelocity = w;
		if ( sleeping is { } s ) Sleeping = s;
	}

	internal void ShapesChanged( bool geometry )
	{
		Change( BodyChange.Shapes | BodyChange.Filter );
		if ( geometry ) MassChanged();
	}

	internal void MassChanged()
	{
		massDirty = true;
		Change( BodyChange.Mass );
	}

	internal bool IsDynamic => Type == PhysicsBodyType.Dynamic;

	internal ref readonly MassProperties ShapeMass
	{
		get
		{
			if ( massDirty && !massDeferred )
			{
				var total = default( MassProperties );
				foreach ( var shape in Shapes )
				{
					if ( shape.Trigger ) continue;
					total += shape.MassProperties();
				}

				shapeMass = total;
				massDirty = false;
			}

			return ref shapeMass;
		}
	}

	internal float Mass
	{
		get
		{
			if ( MassOverride > 0 ) return MassOverride;
			var m = ShapeMass.Mass;
			return m > 0 ? m : 1;
		}
	}

	internal Vector3 LocalMassCenter => OverrideMassCenter ? MassCenterOverride : ShapeMass.Mass > 0 ? new Vector3( ShapeMass.Center ) : Vector3.Zero;

	internal Vector3 WorldMassCenter => Position + Rotation * LocalMassCenter;

	internal (Vector3 Moments, Rotation Axes) Inertia
	{
		get
		{
			if ( InertiaOverride ) return (InertiaOverrideMoments, InertiaOverrideAxes);

			var shapes = ShapeMass;
			if ( shapes.Mass <= 0 )
			{
				// A unit sphere's, so a body without massive shapes still turns
				var unit = 0.4f * Mass;
				return (new Vector3( unit ) * InertiaScale, Rotation.Identity);
			}

			var scaled = shapes.WithMass( Mass );
			var (moments, axes) = scaled.Principal();
			return (moments * InertiaScale, axes);
		}
	}

	internal NVector3 ApplyInverseInertia( NVector3 worldImpulse )
	{
		var (moments, axes) = Inertia;
		var rotation = Rotation * axes;
		var local = (rotation.Inverse * new Vector3( worldImpulse ))._vec;
		local = new NVector3( moments.x > 0 ? local.X / moments.x : 0, moments.y > 0 ? local.Y / moments.y : 0, moments.z > 0 ? local.Z / moments.z : 0 );
		var w = (rotation * new Vector3( local ))._vec;
		if ( LockRoll ) w.X = 0;
		if ( LockPitch ) w.Y = 0;
		if ( LockYaw ) w.Z = 0;
		return w;
	}

	internal Vector3 LockLinear( Vector3 v )
	{
		if ( LockX ) v.x = 0;
		if ( LockY ) v.y = 0;
		if ( LockZ ) v.z = 0;
		return v;
	}

	internal Vector3 LockAngular( Vector3 w )
	{
		if ( LockRoll ) w.x = 0;
		if ( LockPitch ) w.y = 0;
		if ( LockYaw ) w.z = 0;
		return w;
	}

	internal void Impulse( Vector3 impulse, Vector3? point )
	{
		if ( !IsDynamic || !Enabled ) return;
		var linear = LinearVelocity + LockLinear( impulse / Mass );
		Vector3? angular = null;
		if ( point is { } p )
		{
			var r = p - WorldMassCenter;
			angular = AngularVelocity + new Vector3( ApplyInverseInertia( Vector3.Cross( r, impulse )._vec ) );
		}

		WakeForChange();
		SetState( BodyChange.Velocity, linear: linear, angular: angular );
	}

	internal void AngularImpulse( Vector3 impulse )
	{
		if ( !IsDynamic || !Enabled ) return;
		WakeForChange();
		SetState( BodyChange.Velocity, angular: AngularVelocity + new Vector3( ApplyInverseInertia( impulse._vec ) ) );
	}

	internal void WakeForChange()
	{
		if ( !Sleeping ) return;
		SetState( BodyChange.Sleep, sleeping: false );
	}

	internal Vector3 VelocityAt( Vector3 point ) => LinearVelocity + Vector3.Cross( AngularVelocity, point - WorldMassCenter );

	internal BBox Bounds()
	{
		var tx = Transform;
		BBox? bounds = null;
		foreach ( var shape in Shapes )
		{
			var b = shape.Bounds( tx );
			bounds = bounds is { } existing ? existing.AddBBox( b ) : b;
		}

		return bounds ?? new BBox( Position, Position );
	}

	internal PhysicsShape AddShape( PhysicsShape shape, in PhysicsShapeSettings settings )
	{
		ApplySettings( shape, settings );
		PhysicsStats.ShapeAdded( shape.Kind );
		World?.WithWriteLock( () => Shapes.Add( shape ) );
		ShapesChanged( true );
		if ( (settings.Flags & PhysicsShapeCreationFlags.RebuildMass) == 0 ) { /* the caller rebuilds mass itself */ }
		return shape;
	}

	static unsafe void ApplySettings( PhysicsShape shape, in PhysicsShapeSettings settings )
	{
		shape.FunctionMask = (byte)settings.CollisionFunctionMask;
		shape.Trigger = (settings.Flags & PhysicsShapeCreationFlags.Sensor) != 0;
		shape.IgnoreTraces = (settings.Flags & PhysicsShapeCreationFlags.IgnoreTraces) != 0;
		shape.NoMass = (settings.Flags & PhysicsShapeCreationFlags.NoMass) != 0;
		shape.Friction = settings.Friction;
		shape.Elasticity = settings.Elasticity;
		shape.RollingResistance = settings.RollingResistance;
		shape.LocalVelocity = settings.SurfaceVelocity;
		shape.SurfaceIndex = settings.SurfaceIndex >= 0 ? settings.SurfaceIndex : 0;

		if ( settings.SurfaceIndices != IntPtr.Zero && settings.SurfaceCount > 0 )
			shape.MaterialSurfaces = new ReadOnlySpan<int>( (void*)settings.SurfaceIndices, settings.SurfaceCount ).ToArray();

		// Native shapes always carry "solid", whatever tags their creator gives them
		shape.Tags.Add( SolidTag );
		if ( (settings.Flags & PhysicsShapeCreationFlags.Tags) != 0 )
		{
			fixed ( uint* tags = settings.Tags )
			{
				for ( int i = 0; i < 16 && tags[i] != 0; i++ ) shape.Tags.Add( tags[i] );
			}
		}
	}

	internal static readonly uint SolidTag = StringToken.FindOrCreate( "solid" );

	internal void RemoveShape( PhysicsShape shape, bool free )
	{
		var removed = false;
		World?.WithWriteLock( () => removed = Shapes.Remove( shape ) );
		if ( !removed ) return;
		World?.ShapeRemoved( shape );
		ShapesChanged( true );
		if ( free ) shape.Free();
	}

	protected override void OnFree()
	{
		World?.BodyFreed( this );
		base.OnFree();
	}
}

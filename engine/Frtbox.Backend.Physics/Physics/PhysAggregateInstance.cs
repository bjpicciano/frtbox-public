namespace Frtbox.Backend.Physics;

internal sealed class PhysAggregateInstance : NativeObject, IIPhysAggregateInstance
{
	protected override string ManagedHandleType => "PhysAggregate";

	internal readonly PhysicsWorld World;
	internal readonly List<PhysicsBody> Bodies = [];
	internal readonly List<string> Names = [];
	internal readonly List<PhysicsJoint> Joints = [];

	public PhysAggregateInstance( PhysicsWorld world )
	{
		World = world;
		lock ( world.Aggregates ) world.Aggregates.Add( this );
	}

	internal void Add( PhysicsBody body, string name )
	{
		body.Aggregate = this;
		body.AggregateIndex = Bodies.Count;
		Bodies.Add( body );
		Names.Add( name ?? "" );
	}

	internal void BodyRemoved( PhysicsBody body )
	{
		var index = Bodies.IndexOf( body );
		if ( index < 0 ) return;
		Bodies[index] = null;
	}

	IEnumerable<PhysicsBody> Live
	{
		get
		{
			foreach ( var b in Bodies )
				if ( b is { Removed: false } ) yield return b;
		}
	}

	void IIPhysAggregateInstance.WakeUp() { foreach ( var b in Live ) b.WakeForChange(); }

	void IIPhysAggregateInstance.PutToSleep()
	{
		foreach ( var b in Live ) ((IIPhysicsBody)b).Sleep();
	}

	bool IIPhysAggregateInstance.IsAsleep()
	{
		foreach ( var b in Live ) if ( b.IsDynamic && !b.Sleeping ) return false;
		return true;
	}

	void IIPhysAggregateInstance.SetVelocity( Vector3 v ) { foreach ( var b in Live ) ((IIPhysicsBody)b).SetLinearVelocity( v ); }
	void IIPhysAggregateInstance.AddVelocity( Vector3 v ) { foreach ( var b in Live ) ((IIPhysicsBody)b).AddLinearVelocity( v ); }
	void IIPhysAggregateInstance.SetAngularVelocity( Vector3 v ) { foreach ( var b in Live ) ((IIPhysicsBody)b).SetAngularVelocity( v ); }
	void IIPhysAggregateInstance.AddAngularVelocity( Vector3 v ) { foreach ( var b in Live ) ((IIPhysicsBody)b).SetAngularVelocity( b.AngularVelocity + v ); }

	int IIPhysAggregateInstance.GetBodyCount() => Bodies.Count;
	IIPhysicsBody IIPhysAggregateInstance.GetBodyHandle( int i ) => (uint)i < (uint)Bodies.Count ? Bodies[i] : null;
	string IIPhysAggregateInstance.GetBodyName( int i ) => (uint)i < (uint)Names.Count ? Names[i] : "";
	uint IIPhysAggregateInstance.GetBodyNameHash( int i ) => (uint)i < (uint)Names.Count ? StringToken.FindOrCreate( Names[i] ) : 0;

	IIPhysicsBody IIPhysAggregateInstance.GetBodyByNameHash( int i )
	{
		for ( int k = 0; k < Names.Count; k++ )
			if ( StringToken.FindOrCreate( Names[k] ) == (uint)i ) return Bodies[k];
		return null;
	}

	int IIPhysAggregateInstance.GetBodyIndex( IIPhysicsBody body ) => body is PhysicsBody b ? Bodies.IndexOf( b ) : -1;

	IIPhysicsBody IIPhysAggregateInstance.FindBodyByName( string name )
	{
		for ( int k = 0; k < Names.Count; k++ )
			if ( string.Equals( Names[k], name, StringComparison.OrdinalIgnoreCase ) ) return Bodies[k];
		return null;
	}

	int IIPhysAggregateInstance.GetJointCount() => Joints.Count;
	IIPhysicsJoint IIPhysAggregateInstance.GetJointHandle( int nIndex ) => (uint)nIndex < (uint)Joints.Count ? Joints[nIndex] : null;

	void IIPhysAggregateInstance.RemoveJoint( IIPhysicsJoint pJoint )
	{
		if ( pJoint is not PhysicsJoint joint || !Joints.Remove( joint ) ) return;
		((IIPhysicsWorld)World).RemoveJoint( joint );
	}

	Vector3 IIPhysAggregateInstance.GetOrigin()
	{
		foreach ( var b in Live ) return b.Position;
		return default;
	}

	Vector3 IIPhysAggregateInstance.GetMassCenter()
	{
		float mass = 0;
		var sum = Vector3.Zero;
		foreach ( var b in Live )
		{
			sum += b.WorldMassCenter * b.Mass;
			mass += b.Mass;
		}

		return mass > 0 ? sum / mass : default;
	}

	void IIPhysAggregateInstance.SetSurfaceProperties( StringToken name ) { foreach ( var b in Live ) ((IIPhysicsBody)b).SetMaterialIndex( name ); }

	float IIPhysAggregateInstance.GetTotalMass()
	{
		float mass = 0;
		foreach ( var b in Live ) mass += b.Mass;
		return mass;
	}

	void IIPhysAggregateInstance.SetTotalMass( float flMass )
	{
		var total = ((IIPhysAggregateInstance)this).GetTotalMass();
		if ( total <= 0 || flMass <= 0 ) return;
		var scale = flMass / total;
		foreach ( var b in Live ) ((IIPhysicsBody)b).SetMass( b.Mass * scale );
	}

	void IIPhysAggregateInstance.SetLinearDamping( float d ) { foreach ( var b in Live ) ((IIPhysicsBody)b).SetLinearDamping( d ); }
	void IIPhysAggregateInstance.SetAngularDamping( float d ) { foreach ( var b in Live ) ((IIPhysicsBody)b).SetAngularDamping( d ); }

	IIPhysicsWorld IIPhysAggregateInstance.GetWorld() => World;
}

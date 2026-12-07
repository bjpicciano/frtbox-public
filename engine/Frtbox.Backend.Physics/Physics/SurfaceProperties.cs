namespace Frtbox.Backend.Physics;

internal sealed class SurfaceProperties : Fields.CPhysSurfaceProperties, ICPhysSurfaceProperties
{
	public float Friction = 0.8f;
	public float Elasticity;
	public float Density = 2000f;
	public float RollingResistance;
	public float BounceThreshold;

	public string Name => m_name;
	public uint NameHash => m_nameHash;
	public int Index => m_nIndex;

	public SurfaceProperties( string name, string description, int index, int baseIndex, uint baseNameHash )
	{
		m_name = name;
		m_description = description;
		m_nameHash = StringToken.FindOrCreate( name );
		m_baseNameHash = baseNameHash;
		m_nIndex = index;
		m_nBaseIndex = baseIndex;
	}

	void ICPhysSurfaceProperties.UpdatePhysics( float friction, float elasticity, float density, float rollingResistance, float bounceThreshold )
	{
		Friction = friction;
		Elasticity = elasticity;
		Density = density;
		RollingResistance = rollingResistance;
		BounceThreshold = bounceThreshold;
	}
}

internal sealed class SurfacePropertyController : NativeObject, IIPhysSurfacePropertyController
{
	public static readonly SurfacePropertyController Instance = new();

	readonly object sync = new();
	SurfaceProperties[] byIndex = [];
	readonly Dictionary<string, SurfaceProperties> byName = new( StringComparer.OrdinalIgnoreCase );

	SurfacePropertyController()
	{
		Add( "default", null, "" );
	}

	// Lock-free: the array is replaced, never changed
	public SurfaceProperties Get( int index )
	{
		var all = Volatile.Read( ref byIndex );
		return (uint)index < (uint)all.Length ? all[index] : null;
	}

	public SurfaceProperties Find( string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		lock ( sync ) return byName.GetValueOrDefault( name );
	}

	public SurfaceProperties Find( uint token )
	{
		if ( token == 0 ) return null;
		foreach ( var s in Volatile.Read( ref byIndex ) )
			if ( s.NameHash == token ) return s;
		return null;
	}

	SurfaceProperties Add( string name, string baseName, string description )
	{
		lock ( sync )
		{
			if ( byName.TryGetValue( name, out var existing ) ) return existing;

			var parent = baseName is null ? null : byName.GetValueOrDefault( baseName );
			var surface = new SurfaceProperties( name, description, byIndex.Length, parent?.Index ?? -1, parent is null ? 0 : StringToken.FindOrCreate( parent.Name ) );
			if ( parent is not null )
			{
				surface.Friction = parent.Friction;
				surface.Elasticity = parent.Elasticity;
				surface.Density = parent.Density;
				surface.RollingResistance = parent.RollingResistance;
			}

			byName[name] = surface;
			var next = new SurfaceProperties[byIndex.Length + 1];
			byIndex.CopyTo( next, 0 );
			next[^1] = surface;
			Volatile.Write( ref byIndex, next );
			return surface;
		}
	}

	int IIPhysSurfacePropertyController.GetSurfacePropCount() => Volatile.Read( ref byIndex ).Length;

	ICPhysSurfaceProperties IIPhysSurfacePropertyController.GetSurfaceProperty( int nIndex ) => Get( nIndex );

	ICPhysSurfaceProperties IIPhysSurfacePropertyController.AddProperty( string name, string basename, string description )
		=> Add( string.IsNullOrEmpty( name ) ? "default" : name, basename, description ?? "" );
}

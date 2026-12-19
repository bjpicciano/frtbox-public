using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Render;
using Sandbox;

using Material = Frtbox.Backend.Render.Material;

namespace Frtbox.Backend.Resources;

internal sealed unsafe class RuntimeModelBuilder : NativeObject, IModelBuilder
{
	internal readonly List<(IIMesh Mesh, ulong Groups, int Lods)> Meshes = [];
	internal readonly List<string> Groups = [];
	internal readonly List<RuntimeBone> Bones = [];
	internal readonly List<RuntimeAttachment> Attachments = [];
	internal readonly List<BuilderMaterialGroup> MaterialGroups = [];
	internal readonly List<BuilderHitBox> HitBoxes = [];
	internal readonly List<float> LodDistances = [];
	internal readonly List<string> Animations = [];
	internal ulong DefaultMask = ulong.MaxValue;
	internal BBox? ViewBounds, HullBounds;
	internal float Mass;
	internal PhysicsData Physics;
	internal ModelRayTrace Trace;
	internal IKeyValues3 KeyValues;

	void IModelBuilder.DeleteThis() { }
	void IModelBuilder.SetMass( float mass ) => Mass = mass;
	void IModelBuilder.SetHullBounds( Vector3 mins, Vector3 maxs ) => HullBounds = new BBox( mins, maxs );
	void IModelBuilder.SetViewBounds( Vector3 mins, Vector3 maxs ) => ViewBounds = new BBox( mins, maxs );
	void IModelBuilder.SetEyePosition( Vector3 position ) { }
	void IModelBuilder.SetMaxEyeDeflection( float degrees ) { }

	// A copy, as native keeps one: the caller deletes its tree right after, and that frees the nodes.
	bool IModelBuilder.SetModelKeyValues( IKeyValues3 data )
	{
		if ( data is not KeyValues3Node node ) return false;
		var copy = new KeyValues3Node();
		copy.CopyFrom( node );
		KeyValues = copy;
		return true;
	}

	void IModelBuilder.SetLODSwitchDistance( int lod, float distance )
	{
		if ( lod < 0 || lod > 64 ) return;
		while ( LodDistances.Count <= lod ) LodDistances.Add( 0 );
		LodDistances[lod] = distance;
	}

	void IModelBuilder.AddRunTimeMesh( IIMesh mesh, ulong meshGroupMask, int lodGroupMask )
	{
		if ( mesh is not null ) Meshes.Add( (mesh, meshGroupMask, lodGroupMask) );
	}

	void IModelBuilder.AddRunTimeBone( string boneName, string parentName, Vector3 position, Rotation rotation, BBox bounds )
		=> Bones.Add( new RuntimeBone( boneName ?? "", parentName ?? "", new Transform( position, rotation ), bounds ) );

	// An attachment here follows its one parent bone wholly: the engine adds every one with weight 1, rotating with the bone
	void IModelBuilder.AddRunTimeAttachment( string name, string parentName, Vector3 position, Rotation rotation, float weight, bool ignoreRotation )
		=> Attachments.Add( new RuntimeAttachment( name ?? "", parentName ?? "", new Transform( position, rotation ) ) );

	int IModelBuilder.AddMeshGroup( string name )
	{
		Groups.Add( name ?? "" );
		return Groups.Count - 1;
	}

	ICBuilderMaterialGroup IModelBuilder.AddMaterialGroup()
	{
		var group = new BuilderMaterialGroup();
		MaterialGroups.Add( group );
		return group;
	}

	ICBuilderHitBox IModelBuilder.AddHitBox( string setName, string name )
	{
		var box = new BuilderHitBox( setName ?? "default", name ?? "" );
		HitBoxes.Add( box );
		return box;
	}

	void IModelBuilder.SetDefaultMeshGroupMask( ulong mask ) => DefaultMask = mask == 0 ? ulong.MaxValue : mask;

	void IModelBuilder.SetPhysics_Runtime( ICPhysBodyDescArray bodies )
	{
		if ( bodies is PhysBodyDescArray array ) Physics = array.Build( "" );
	}

	void IModelBuilder.AppendSkeletonsFromChildResources( bool sortBones ) { }

	void IModelBuilder.AddAnimationGroupRuntime( ICAnimationGroupBuilder animation )
	{
		if ( animation is AnimationGroupBuilder a ) Animations.AddRange( a.Names );
	}

	void IModelBuilder.SetTraceMesh( IntPtr vertices, int vertexCount, IntPtr indices, int indexCount )
	{
		if ( vertices == IntPtr.Zero || indices == IntPtr.Zero || vertexCount < 3 || indexCount < 3 ) return;
		Trace = new ModelRayTrace( new ReadOnlySpan<Vector3>( (void*)vertices, vertexCount ).ToArray(), new ReadOnlySpan<int>( (void*)indices, indexCount ).ToArray() );
	}

	IIModel IModelBuilder.CreateRuntimeModel( string resourceName, bool anonymous ) => new RuntimeModel( resourceName, anonymous, this );

}

internal sealed class RuntimeModelBuilderFactory : IModelBuilderStatic
{
	IModelBuilder IModelBuilderStatic.Create() => new RuntimeModelBuilder();
}

internal readonly record struct RuntimeBone( string Name, string Parent, Transform Local, BBox Bounds );

internal readonly record struct RuntimeAttachment( string Name, string Parent, Transform Local );

internal sealed class BuilderMaterialGroup : NativeObject, ICBuilderMaterialGroup
{
	public string Name { get; private set; } = "";
	public List<IIMaterial> Materials { get; } = [];

	void ICBuilderMaterialGroup.SetName( string name ) => Name = name ?? "";

	void ICBuilderMaterialGroup.AddMaterial( IIMaterial hMat )
	{
		// The group keeps its materials alive, as native's strong references did
		(hMat as NativeResource)?.AddStrongHandle();
		Materials.Add( hMat );
	}
}

internal sealed unsafe class BuilderHitBox( string set, string name ) : NativeObject, ICBuilderHitBox
{
	public string Set { get; } = set;
	public string Name { get; } = name;
	public string Bone { get; private set; } = "";
	public string Surface { get; private set; } = "";
	public List<string> Tags { get; } = [];
	public byte Shape { get; private set; }
	public Vector3 Min { get; private set; }
	public Vector3 Max { get; private set; }
	public float Radius { get; private set; }
	public Vector3[] Points { get; private set; } = [];

	void ICBuilderHitBox.SetBoneName( string name ) => Bone = name ?? "";
	void ICBuilderHitBox.SetSurface( string name ) => Surface = name ?? "";
	void ICBuilderHitBox.AddTag( string tag ) { if ( !string.IsNullOrEmpty( tag ) ) Tags.Add( tag ); }
	void ICBuilderHitBox.SetBox( Vector3 mins, Vector3 maxs ) { Shape = 0; Min = mins; Max = maxs; }
	void ICBuilderHitBox.SetSphere( Vector3 center, float radius ) { Shape = 1; Min = center; Max = center; Radius = radius; }
	void ICBuilderHitBox.SetCapsule( Vector3 start, Vector3 end, float radius ) { Shape = 2; Min = start; Max = end; Radius = radius; }

	public static bool HasVolume( Vector3[] p )
	{
		const float thickness = 1e-3f;
		if ( p.Length < 4 || p.Any( v => !float.IsFinite( v.x ) || !float.IsFinite( v.y ) || !float.IsFinite( v.z ) ) ) return false;
		var a = p[0];
		var b = p.MaxBy( v => (v - a).LengthSquared );
		var line = b - a;
		if ( line.Length < thickness ) return false;
		var axis = line.Normal;
		var c = p.MaxBy( v => Vector3.Cross( v - a, axis ).LengthSquared );
		if ( Vector3.Cross( c - a, axis ).Length < thickness ) return false;
		var normal = Vector3.Cross( line, c - a ).Normal;
		return p.Max( v => MathF.Abs( Vector3.Dot( v - a, normal ) ) ) >= thickness;
	}

	void ICBuilderHitBox.SetHull( IntPtr points, int count )
	{
		Shape = 4;
		Points = points == IntPtr.Zero || count <= 0 ? [] : new ReadOnlySpan<Vector3>( (void*)points, count ).ToArray();
		if ( Points.Length > 0 )
		{
			var box = BBox.FromPoints( Points );
			Min = box.Mins;
			Max = box.Maxs;
		}
	}
}

internal sealed class AnimationGroupBuilder : NativeObject, ICAnimationGroupBuilder
{
	public List<string> Names { get; } = [];

	void ICAnimationGroupBuilder.DeleteThis() { }

	int ICAnimationGroupBuilder.AddAnimation()
	{
		Names.Add( "" );
		return Names.Count - 1;
	}

	void ICAnimationGroupBuilder.SetName( int nAnimation, string pName )
	{
		if ( nAnimation >= 0 && nAnimation < Names.Count ) Names[nAnimation] = pName ?? "";
	}

	void ICAnimationGroupBuilder.AddFrame( int nAnimation, IntPtr pBoneTransforms, int nNumBoneTransforms ) { }
	void ICAnimationGroupBuilder.SetFrameRate( int nAnimation, float fps ) { }
	void ICAnimationGroupBuilder.SetLooping( int nAnimation, bool looping ) { }
	void ICAnimationGroupBuilder.SetDelta( int nAnimation, bool delta ) { }
	void ICAnimationGroupBuilder.SetDisableInterpolation( int nAnimation, bool disableInterpolation ) { }
}

internal sealed class AnimationGroupBuilderFactory : ICAnimationGroupBuilderStatic
{
	ICAnimationGroupBuilder ICAnimationGroupBuilderStatic.Create() => new AnimationGroupBuilder();
}

internal sealed class ModelHitBoxSet( string name, ModelHitBox[] boxes ) : NativeObject, ICHitBoxSet
{
	public string Name { get; } = name;

	protected override void OnFree()
	{
		foreach ( var b in boxes ) b.Free();
		base.OnFree();
	}

	string ICHitBoxSet.m_name { get => Name; set { } }
	string ICHitBoxSet.m_SourceFilename { get => ""; set { } }
	int ICHitBoxSet.numhitboxes() => boxes.Length;
	ICHitBox ICHitBoxSet.pHitbox( int nIndex ) => nIndex >= 0 && nIndex < boxes.Length ? boxes[nIndex] : null;
}

// Hull points and planes live in unmanaged memory: managed code reads them through pointers.
internal sealed unsafe class ModelHitBox : NativeObject, ICHitBox
{
	readonly BuilderHitBox source;
	readonly ushort index;
	Vector3* points;
	Plane* planes;
	int planeCount;

	public ModelHitBox( BuilderHitBox source, int index )
	{
		this.source = source;
		this.index = (ushort)index;
		if ( source.Points.Length == 0 ) return;

		points = (Vector3*)NativeMemory.Alloc( (nuint)(source.Points.Length * sizeof( Vector3 )) );
		for ( int i = 0; i < source.Points.Length; i++ ) points[i] = source.Points[i];
		var faces = HullPlanes( source.Points );
		planeCount = faces.Count;
		planes = (Plane*)NativeMemory.Alloc( (nuint)(Math.Max( 1, faces.Count ) * sizeof( Plane )) );
		for ( int i = 0; i < faces.Count; i++ ) planes[i] = faces[i];
	}

	public string Bone => source.Bone;

	protected override void OnFree()
	{
		if ( points is not null ) NativeMemory.Free( points );
		if ( planes is not null ) NativeMemory.Free( planes );
		points = null;
		planes = null;
		base.OnFree();
	}

	static List<Plane> HullPlanes( Vector3[] p )
	{
		var result = new List<Plane>();
		int n = Math.Min( p.Length, 64 );
		for ( int a = 0; a < n; a++ )
			for ( int b = a + 1; b < n; b++ )
				for ( int c = b + 1; c < n; c++ )
				{
					var normal = Vector3.Cross( p[b] - p[a], p[c] - p[a] );
					if ( normal.Length < 1e-6f ) continue;
					normal = normal.Normal;
					float d = Vector3.Dot( normal, p[a] );
					bool front = false, back = false;
					for ( int i = 0; i < n && !(front && back); i++ )
					{
						var s = Vector3.Dot( normal, p[i] ) - d;
						if ( s > 1e-3f ) front = true;
						else if ( s < -1e-3f ) back = true;
					}
					if ( front && back ) continue;
					if ( front ) { normal = -normal; d = -d; }
					if ( !result.Any( x => Vector3.Dot( x.Normal, normal ) > 0.9999f && MathF.Abs( x.Distance - d ) < 1e-3f ) ) result.Add( new Plane( normal, d ) );
				}
		return result;
	}

	Vector3 ICHitBox.m_vMinBounds { get => source.Min; set { } }
	Vector3 ICHitBox.m_vMaxBounds { get => source.Max; set { } }
	string ICHitBox.m_name { get => source.Name; set { } }
	string ICHitBox.m_sSurfaceProperty { get => source.Surface; set { } }
	string ICHitBox.m_sBoneName { get => source.Bone; set { } }
	float ICHitBox.m_flShapeRadius { get => source.Radius; set { } }
	uint ICHitBox.m_nBoneNameHash { get => new StringToken( source.Bone ).Value; set { } }
	Color32 ICHitBox.m_cRenderColor { get => Color32.White; set { } }
	ushort ICHitBox.m_nHitBoxIndex { get => index; set { } }
	byte ICHitBox.m_nShapeType { get => source.Shape; set { } }
	bool ICHitBox.m_bForcedTransform { get => false; set { } }
	bool ICHitBox.m_bTranslationOnly { get => false; set { } }
	bool ICHitBox.m_bVisible { get => true; set { } }
	bool ICHitBox.m_bSelected { get => false; set { } }
	string ICHitBox.GetTag( int index ) => index >= 0 && index < source.Tags.Count ? source.Tags[index] : null;

	IntPtr ICHitBox.GetHullPlanes( out int count )
	{
		count = planeCount;
		return (IntPtr)planes;
	}

	int ICHitBox.GetHullPointCount() => source.Points.Length;
	IntPtr ICHitBox.GetHullPoints() => (IntPtr)points;
}

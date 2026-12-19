using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Sandbox;

using Material = Frtbox.Backend.Render.Material;

namespace Frtbox.Backend.Resources;

internal readonly record struct RuntimeDrawCall( Material Material, int Primitive, int StartIndex, int IndexCount, int StartVertex, int VertexCount );

internal sealed class RuntimeMesh( string name, Material material, int primitive ) : NativeResource, IIMesh
{
	public string Name { get; } = name ?? "";
	public Material Material { get; set; } = material;
	public int Primitive { get; set; } = primitive;
	public BBox? Bounds { get; set; }
	public float UvDensity { get; set; }
	public (int Start, int Count)? VertexRange { get; set; }
	public (int Start, int Count)? IndexRange { get; set; }
	public bool HasVertexBuffer { get; set; }
	public bool HasIndexBuffer { get; set; }
	public int MorphCount { get; set; }
	public List<string> MorphNames { get; } = [];
	public List<RuntimeDrawCall> DrawCalls { get; } = [];

	// A draw call per sub mesh, as native's run-time mesh (an aggregate's model with two sub meshes takes three fragments).
	public IReadOnlyList<RuntimeDrawCall> Draws => HasVertexBuffer
		? [new RuntimeDrawCall( Material, Primitive, IndexRange?.Start ?? 0, IndexRange?.Count ?? 0, VertexRange?.Start ?? 0, VertexRange?.Count ?? 0 ), .. DrawCalls]
		: DrawCalls;
}

internal sealed unsafe partial class ModelMeshQueries
{
	static Material MaterialOf( IIMaterial m ) => m as Material;

	IIMesh IMeshGlueStatic.CreateRenderMesh( IIMaterial material, int primType, string name ) => new RuntimeMesh( name, MaterialOf( material ), primType );

	void IMeshGlueStatic.SetMeshMaterial( IIMesh mesh, IIMaterial material )
	{
		if ( mesh is RuntimeMesh m ) m.Material = MaterialOf( material );
	}

	void IMeshGlueStatic.SetMeshPrimType( IIMesh mesh, int primType )
	{
		if ( mesh is RuntimeMesh m ) m.Primitive = primType;
	}

	void IMeshGlueStatic.SetMeshBounds( IIMesh mesh, Vector3 mins, Vector3 maxs )
	{
		if ( mesh is RuntimeMesh m ) m.Bounds = new BBox( mins, maxs );
	}

	void IMeshGlueStatic.SetMeshUvDensity( IIMesh mesh, float density )
	{
		if ( mesh is RuntimeMesh m ) m.UvDensity = density;
	}

	void IMeshGlueStatic.SetMeshVertexRange( IIMesh mesh, int start, int count )
	{
		if ( mesh is RuntimeMesh m ) m.VertexRange = (start, count);
	}

	void IMeshGlueStatic.SetMeshIndexRange( IIMesh mesh, int start, int count )
	{
		if ( mesh is RuntimeMesh m ) m.IndexRange = (start, count);
	}

	int IMeshGlueStatic.AddMeshDrawCall( IIMesh mesh, IIMaterial material, int primType, int startIndex, int indexCount, int startVertex, int vertexCount )
	{
		if ( mesh is not RuntimeMesh m ) return -1;
		m.DrawCalls.Add( new RuntimeDrawCall( MaterialOf( material ), primType, startIndex, indexCount, startVertex, vertexCount ) );
		return m.DrawCalls.Count - 1;
	}

	void IMeshGlueStatic.SetMeshVertexBuffer( IIMesh mesh )
	{
		if ( mesh is RuntimeMesh m ) m.HasVertexBuffer = true;
	}

	void IMeshGlueStatic.SetMeshIndexBuffer( IIMesh mesh )
	{
		if ( mesh is RuntimeMesh m ) m.HasIndexBuffer = true;
	}

	void IMeshGlueStatic.SetMeshMorphData( IIMesh mesh, int vertexCount, IntPtr morphDescs, int numMorphs, string morphNames )
	{
		if ( mesh is not RuntimeMesh m ) return;
		m.MorphCount = Math.Max( numMorphs, 0 );

		m.MorphNames.Clear();
		if ( morphDescs == IntPtr.Zero || numMorphs <= 0 ) return;
		var bytes = System.Text.Encoding.UTF8.GetBytes( morphNames ?? "" );
		foreach ( var d in new ReadOnlySpan<MorphDesc>( (void*)morphDescs, numMorphs ) )
			m.MorphNames.Add( d.NameOffset >= 0 && d.NameLength >= 0 && d.NameOffset + d.NameLength <= bytes.Length ? System.Text.Encoding.UTF8.GetString( bytes, d.NameOffset, d.NameLength ) : "" );
	}

	ICPhysicsData IMeshGlueStatic.BuildAggregateData( ICPhysBodyDescArray bodies ) => bodies is PhysBodyDescArray array ? array.Build( "" ) : null;

	[System.Runtime.InteropServices.StructLayout( System.Runtime.InteropServices.LayoutKind.Sequential )]
	struct MorphDesc
	{
		public int NameOffset, NameLength, StartDelta, NumDeltas;
	}
}

internal sealed partial class RuntimeModel : NativeResource, IIModel, Frtbox.Backend.Physics.IAggregateSource
{
	public readonly record struct Part( RuntimeMesh Mesh, ulong MeshGroupMask, int LodMask );

	readonly List<Part> meshes = [];
	readonly List<string> meshGroups;
	readonly List<Material> materials = [];
	readonly BBox? viewBounds;
	readonly RuntimeBone[] bones;
	readonly Transform[] boneModel;
	readonly RuntimeAttachment[] attachments;
	readonly List<(string Name, IIMaterial[] Materials)> groups = [];
	readonly ModelHitBoxSet[] hitboxSets;
	readonly PhysicsData physics;
	readonly float[] lodDistances;
	readonly string[] animations;
	readonly BBox? hullBounds;
	readonly ModelRayTrace trace;
	readonly IKeyValues3 keyValues;

	public string Name { get; }
	public bool Anonymous { get; }
	public ulong DefaultMeshGroupMask { get; }

	public IReadOnlyList<Part> Meshes => meshes;

	public RuntimeModel( string name, bool anonymous, RuntimeModelBuilder b )
	{
		Name = NativeName( name );
		Anonymous = anonymous;
		DefaultMeshGroupMask = b.DefaultMask;
		keyValues = b.KeyValues;
		meshGroups = [.. b.Groups];
		foreach ( var (m, g, l) in b.Meshes )
		{
			if ( m is not RuntimeMesh mesh ) continue;
			// The model keeps its meshes alive, as native's strong references did
			mesh.AddStrongHandle();
			meshes.Add( new Part( mesh, g == 0 ? ulong.MaxValue : g, l == 0 ? 1 : l ) );
			foreach ( var call in mesh.Draws )
				if ( call.Material is not null && !materials.Contains( call.Material ) ) materials.Add( call.Material );
		}

		if ( b.ViewBounds is { } v && v.Size.Length > 0 ) viewBounds = v;
		bones = [.. b.Bones];
		boneModel = new Transform[bones.Length];
		for ( int i = 0; i < bones.Length; i++ )
		{
			var parent = Array.FindIndex( bones, 0, i, x => string.Equals( x.Name, bones[i].Parent, StringComparison.OrdinalIgnoreCase ) );
			boneModel[i] = parent >= 0 ? boneModel[parent].ToWorld( bones[i].Local ) : bones[i].Local;
		}

		attachments = [.. b.Attachments];
		foreach ( var g in b.MaterialGroups ) groups.Add( (g.Name, [.. g.Materials]) );
		hitboxSets = [.. b.HitBoxes.Select( ( h, i ) => (Box: h, Index: i) ).Where( x => x.Box.Shape != 4 || BuilderHitBox.HasVolume( x.Box.Points ) )
			.GroupBy( x => x.Box.Set, StringComparer.OrdinalIgnoreCase ).Select( g => new ModelHitBoxSet( g.Key, [.. g.Select( x => new ModelHitBox( x.Box, x.Index ) )] ) )];
		physics = b.Physics;
		trace = b.Trace;
		lodDistances = [.. b.LodDistances];
		animations = [.. b.Animations];
		hullBounds = b.HullBounds;
	}

	static string NativeName( string name )
	{
		name = (name ?? "").Replace( '\\', '/' );
		while ( name.Contains( "//", StringComparison.Ordinal ) ) name = name.Replace( "//", "/", StringComparison.Ordinal );
		name = name.TrimStart( '/' );
		if ( name.Length == 0 ) name = "sbox_procedural_model";
		return name.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) ? name : name + ".vmdl";
	}

	public BBox Bounds
	{
		get
		{
			if ( viewBounds is { } b ) return b;
			BBox? all = null;
			foreach ( var m in meshes )
				if ( m.Mesh.Bounds is { } mb ) all = all is { } a ? a.AddBBox( mb ) : mb;
			return all ?? hullBounds ?? default;
		}
	}

	protected override void OnUnreferenced()
	{
		if ( Anonymous ) Free();
	}

	protected override void OnFree()
	{
		foreach ( var m in meshes ) m.Mesh.RemoveStrongHandle();
		meshes.Clear();
		foreach ( var (_, list) in groups )
			foreach ( var m in list ) (m as NativeResource)?.RemoveStrongHandle();
		foreach ( var set in hitboxSets ) set.Free();
		base.OnFree();
	}

	int BoneIndex( string name ) => Array.FindIndex( bones, x => string.Equals( x.Name, name, StringComparison.OrdinalIgnoreCase ) );

	Material DrawCallMaterial( int mesh, int drawCall )
	{
		if ( mesh < 0 || mesh >= meshes.Count ) return null;
		var calls = meshes[mesh].Mesh.Draws;
		return drawCall >= 0 && drawCall < calls.Count ? calls[drawCall].Material : null;
	}

	int MaterialGroupIndex( StringToken name )
	{
		if ( name == new StringToken( "default" ) ) return 0;
		for ( int i = 0; i < groups.Count; i++ )
			if ( new StringToken( groups[i].Name ) == name ) return i + 1;
		return groups.Count == 0 ? 0 : -1;
	}

	string IIModel.GetModelName() => Name;
	string IIModel.GetBaseModelName() => Name;
	bool IIModel.IsTranslucent() => meshes.Any( m => m.Mesh.Draws.Count > 0 ) && meshes.All( m => m.Mesh.Draws.All( d => DrawFlags.IsTranslucent( d.Material ) ) );
	bool IIModel.IsTranslucentTwoPass() => meshes.Any( m => m.Mesh.Draws.Any( d => DrawFlags.IsTranslucent( d.Material ) ) ) && !((IIModel)this).IsTranslucent();
	int IIModel.GetDrawCallFlags( int mesh, int sceneObject, int drawCall ) => DrawFlags.Of( DrawCallMaterial( mesh, drawCall ) );

	string[] flexControllers;
	string[] FlexControllers => flexControllers ??= [.. meshes.SelectMany( m => m.Mesh.MorphNames ).Where( n => n.Length > 0 ).Distinct( StringComparer.Ordinal )];
	int IIModel.NumFlexControllers() => FlexControllers.Length;
	string IIModel.GetFlexControllerName( int index ) => index >= 0 && index < FlexControllers.Length ? FlexControllers[index] : null;

	void IIModel.GetSceneObjectBounds( int mesh, int sceneObject, out Vector3 mins, out Vector3 maxs )
	{
		var bounds = mesh >= 0 && mesh < meshes.Count ? meshes[mesh].Mesh.Bounds ?? Bounds : default;
		(mins, maxs) = (bounds.Mins, bounds.Maxs);
	}
	int IIModel.GetNumMeshes() => meshes.Count;
	bool IIModel.HasSceneObjects() => meshes.Any( m => m.Mesh.Draws.Count > 0 );
	int IIModel.GetNumMeshGroups() => meshGroups.Count;
	ulong IIModel.GetDefaultMeshGroupMask() => DefaultMeshGroupMask;
	ulong IIModel.GetMeshGroupMaskForMesh( int mesh ) => mesh >= 0 && mesh < meshes.Count ? meshes[mesh].MeshGroupMask : 0;
	int IIModel.ComputeMaxLODLevelUsedByModel() => 0;
	int IIModel.LODLevelForScreenSize( float width, float scale ) => 0;
	BBox IIModel.GetMeshBounds() => Bounds;
	BBox IIModel.GetModelRenderBounds() => Bounds;
	string IIModel.GetMeshName( int mesh ) => mesh >= 0 && mesh < meshes.Count ? meshes[mesh].Mesh.Name : "";

	void IIModel.GetTotalMeshCounts( out int totalVertices, out int totalTriangles, out int totalDrawCalls )
	{
		totalVertices = totalTriangles = totalDrawCalls = 0;
		for ( int i = 0; i < meshes.Count; i++ )
		{
			((IIModel)this).GetMeshInfo( i, out var vertices, out var triangles, out var draws, out _, out _, out _, out _ );
			totalVertices += vertices;
			totalTriangles += triangles;
			totalDrawCalls += draws;
		}
	}

	void IIModel.GetMeshInfo( int mesh, out int vertexCount, out int triangleCount, out int drawCallCount, out int lodMask, out int translucencyType, out Vector3 boundsMin, out Vector3 boundsMax )
	{
		vertexCount = triangleCount = drawCallCount = lodMask = translucencyType = 0;
		boundsMin = boundsMax = default;
		if ( mesh < 0 || mesh >= meshes.Count ) return;

		var part = meshes[mesh];
		foreach ( var draw in part.Mesh.Draws )
		{
			vertexCount += draw.VertexCount;
			if ( draw.Primitive == (int)Graphics.PrimitiveType.Triangles ) triangleCount += draw.IndexCount / 3;
			drawCallCount++;
		}

		lodMask = part.LodMask;
		var bounds = part.Mesh.Bounds ?? Bounds;
		(boundsMin, boundsMax) = (bounds.Mins, bounds.Maxs);
	}

	void IIModel.GetDrawCallInfo( int mesh, int drawCall, out int vertexCount, out int indexCount, out int primitiveType, out float uvDensity, out int instanceCount, out int alphaBlended, out int startIndex, out int baseVertex )
	{
		vertexCount = indexCount = primitiveType = instanceCount = alphaBlended = startIndex = baseVertex = 0;
		uvDensity = 0;
		if ( mesh < 0 || mesh >= meshes.Count ) return;
		var calls = meshes[mesh].Mesh.Draws;
		if ( drawCall < 0 || drawCall >= calls.Count ) return;

		var call = calls[drawCall];
		vertexCount = call.VertexCount;
		indexCount = call.IndexCount;
		primitiveType = call.Primitive;
		uvDensity = meshes[mesh].Mesh.UvDensity;
		instanceCount = 1;
		alphaBlended = DrawFlags.IsTranslucent( call.Material ) ? 1 : 0;
		startIndex = call.StartIndex;
		baseVertex = call.StartVertex;
	}

	int IIModel.GetNumSceneObjects( int mesh ) => mesh >= 0 && mesh < meshes.Count ? 1 : 0;
	int IIModel.GetNumDrawCalls( int mesh, int sceneObject ) => mesh >= 0 && mesh < meshes.Count ? meshes[mesh].Mesh.Draws.Count : 0;
	IIMaterial IIModel.GetMaterial( int mesh, int sceneObject, int drawCall ) => DrawCallMaterial( mesh, drawCall );
	IIMaterial IIModel.GetDrawCallMaterial( int mesh, int drawCall ) => DrawCallMaterial( mesh, drawCall );
	int IIModel.GetMaterialIndexCount() => materials.Count;
	IIMaterial IIModel.GetMaterialByIndex( int index ) => index >= 0 && index < materials.Count ? materials[index] : null;

	int IIModel.GetNumMaterialGroups() => 1 + groups.Count;
	string IIModel.GetMaterialGroupName( int iGroup ) => iGroup == 0 ? "default" : iGroup > 0 && iGroup <= groups.Count ? groups[iGroup - 1].Name : null;
	int IIModel.GetMaterialGroupIndex( StringToken nGroup ) => MaterialGroupIndex( nGroup );
	int IIModel.GetNumMaterialsInGroup( int iGroup ) => iGroup == 0 ? materials.Count : iGroup > 0 && iGroup <= groups.Count ? groups[iGroup - 1].Materials.Length : 0;

	IIMaterial IIModel.GetMaterialInGroup( int iGroup, int iIndex )
	{
		IIMaterial[] list = iGroup == 0 ? [.. materials] : iGroup > 0 && iGroup <= groups.Count ? groups[iGroup - 1].Materials : [];
		return iIndex >= 0 && iIndex < list.Length ? list[iIndex] : null;
	}

	int IIModel.NumBones() => bones.Length;
	int IIModel.FindBoneIndex( string name ) => BoneIndex( name );

	int IIModel.FindBoneIndexByHash( uint name )
	{
		for ( int i = 0; name != 0 && i < bones.Length; i++ )
			if ( new StringToken( bones[i].Name ).Value == name ) return i;
		return -1;
	}

	bool IIModel.GetBoneRenderBounds( string boneName, out Vector3 center, out Vector3 size )
	{
		center = size = default;
		return ((Frtbox.Backend.Animation.IAnimatedModel)this).AnimationData?.TryGetBoneBox( boneName, out center, out size ) ?? false;
	}
	string IIModel.boneName( int iBone ) => iBone >= 0 && iBone < bones.Length ? bones[iBone].Name : null;
	int IIModel.boneParent( int iBone ) => iBone >= 0 && iBone < bones.Length ? Array.FindIndex( bones, 0, iBone, x => string.Equals( x.Name, bones[iBone].Parent, StringComparison.OrdinalIgnoreCase ) ) : -1;
	Transform IIModel.GetBoneTransform( int iBone ) => iBone >= 0 && iBone < bones.Length ? boneModel[iBone] : Transform.Zero;
	Vector3 IIModel.bonePosParentSpace( int iBone ) => iBone >= 0 && iBone < bones.Length ? bones[iBone].Local.Position : default;
	Rotation IIModel.boneRotParentSpace( int iBone ) => iBone >= 0 && iBone < bones.Length ? bones[iBone].Local.Rotation : Rotation.Identity;
	NativeEngine.BoneFlags IIModel.boneFlags( int iBone ) => default;
	bool IIModel.HasSkinnedMeshes() => bones.Length > 0;

	int IIModel.GetNumAttachments() => attachments.Length;
	string IIModel.GetAttachmentNameFromIndex( int index ) => index >= 0 && index < attachments.Length ? attachments[index].Name : null;

	bool IIModel.GetAttachmentTransform( StringToken name, out Transform tx )
	{
		foreach ( var a in attachments )
		{
			if ( new StringToken( a.Name ) != name ) continue;
			var bone = BoneIndex( a.Parent );
			tx = bone >= 0 ? boneModel[bone].ToWorld( a.Local ) : a.Local;
			return true;
		}
		tx = Transform.Zero;
		return false;
	}

	ICAttachment IIModel.GetAttachment( int index ) => index >= 0 && index < attachments.Length ? new Attachment( attachments[index] ) : null;

	sealed class Attachment( RuntimeAttachment a ) : NativeObject, ICAttachment
	{
		string ICAttachment.m_name { get => a.Name; set { } }
		byte ICAttachment.m_nInfluences { get => 1; set { } }
		bool ICAttachment.m_bIgnoreRotation { get => false; set { } }
		string ICAttachment.GetInfluenceName( int index ) => index == 0 ? a.Parent : "";
		Vector3 ICAttachment.GetInfluenceOffset( int index ) => index == 0 ? a.Local.Position : default;
		Rotation ICAttachment.GetInfluenceRotation( int index ) => index == 0 ? a.Local.Rotation : Rotation.Identity;
	}

	int IIModel.GetNumBodyParts() => 0;

	bool IIModel.HasPhysics() => physics is not null;
	ICPhysicsData IIModel.GetPhysicsContainer() => physics;
	bool IIModel.MeshTrace( MeshTraceInput input, ref MeshTraceOutput output ) => trace?.Trace( input, ref output ) ?? false;
	Frtbox.Backend.Physics.PhysicsAggregateDescription Frtbox.Backend.Physics.IAggregateSource.Physics => physics?.Aggregate;
	BBox IIModel.GetPhysicsBounds() => physics?.Bounds ?? hullBounds ?? Bounds;

	int IIModel.GetHitboxSetCount( int nMesh ) => hitboxSets.Length;
	ICHitBoxSet IIModel.GetHitboxSetByIndex( int nIndex, int nMesh ) => nIndex >= 0 && nIndex < hitboxSets.Length ? hitboxSets[nIndex] : null;
	ICHitBoxSet IIModel.FindHitboxSetByName( string pName, int nMesh ) => hitboxSets.FirstOrDefault( s => string.Equals( s.Name, pName, StringComparison.OrdinalIgnoreCase ) );
	int IIModel.FindHitboxSetIndexByName( string pName, int nMesh ) => Array.FindIndex( hitboxSets, s => string.Equals( s.Name, pName, StringComparison.OrdinalIgnoreCase ) );
	int IIModel.GetBoneIndexForHitbox( ICHitBox pHitBox ) => pHitBox is ModelHitBox h ? BoneIndex( h.Bone ) : -1;

	int IIModel.GetLODSwitchDistanceCount() => lodDistances.Length;
	float IIModel.GetLODSwitchDistance( int index ) => index >= 0 && index < lodDistances.Length ? lodDistances[index] : 0;
	int IIModel.GetNumAnim() => animations.Length;
	string IIModel.GetAnimationName( int nAnimation ) => nAnimation >= 0 && nAnimation < animations.Length ? animations[nAnimation] : null;
	IKeyValues3 IIModel.FindModelSubKey( string name ) => string.IsNullOrEmpty( name ) ? null : (keyValues as KeyValues3Node)?.Member( name, false );
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Render;
using Frtbox.Import.Models;
using Sandbox;
using N = System.Numerics;

using Material = Frtbox.Backend.Render.Material;

namespace Frtbox.Backend.Resources;

internal sealed partial class ModelResource : NativeResource, IIModel, Frtbox.Backend.Physics.IAggregateSource
{
	// Waited for on first use while the load is pending (Settle); the backing fields are set only by Fill
	ModelData data { get { Settle(); return loadedData; } }
	ModelLayout layout { get { Settle(); return loadedLayout; } }
	PhysicsData physics { get { Settle(); return loadedPhysics; } }
	ModelAttachment[] attachments { get { Settle(); return loadedAttachments; } }
	ModelData loadedData;
	ModelLayout loadedLayout;
	PhysicsData loadedPhysics;
	ModelAttachment[] loadedAttachments = [];
	bool error;
	int version;
	Task<ModelData> pending;

	public ModelResource( string path, Guid guid, ModelData data, bool error )
	{
		Path = path;
		Guid = guid;
		Replace( data, error );
	}

	public ModelResource( string path, Guid guid, Task<ModelData> load )
	{
		Path = path;
		Guid = guid;
		pending = load;
	}

	public string Path { get; set; }

	public Guid Guid { get; }

	public bool Error { get { Settle(); return error; } }

	public ModelData Data => data;

	public ModelLayout Layout => layout;

	public int Version { get { Settle(); return version; } }

	public bool Ready => Volatile.Read( ref pending ) is not { } load || load.IsCompleted;

	public bool LoadedWithError => Volatile.Read( ref pending ) is { } load ? load.IsCompletedSuccessfully && load.Result.IsError : error;

	bool INativeResource.IsError => Error;
	Guid INativeResource.ResourceGuid => Guid;
	bool INativeResource.IsLoaded => Ready;

	// One reentrant lock shared with Replace and the on-demand parts; the main thread waits without running queued work (NoReentry).
	void Settle()
	{
		if ( Volatile.Read( ref pending ) is null ) return;
		using var noReentry = Frtbox.Backend.Core.NoReentry.Enter();
		lock ( this )
		{
			if ( pending is not { } load ) return;
			ModelData loaded;
			// A load cut short at shutdown is the error model rather than an exception from whatever first read the model
			try { loaded = load.GetAwaiter().GetResult(); }
			catch ( Exception e ) when ( e is ObjectDisposedException or OperationCanceledException ) { loaded = new ModelData { Path = Path, IsError = true }; }
			Fill( loaded, loaded.IsError );
			Volatile.Write( ref pending, null );
		}
	}

	public void Replace( ModelData newData, bool error )
	{
		lock ( this )
		{
			Volatile.Write( ref pending, null );
			Fill( newData, error );
		}
	}

	void Fill( ModelData newData, bool error )
	{
		loadedData = newData ?? new ModelData { Path = Path };
		this.error = error;
		loadedLayout = new ModelLayout( loadedData );
		// The previous physics, key values and hitboxes may still be held by managed code: they stay valid, unshared
		// A model's own physics is named as native names an embedded container; the engine caches it by handle, not name
		loadedPhysics = loadedData.Collision.Count > 0 ? ModelPhysics.Build( "embedded_physics.vphys", Guid, loadedData ) : null;
		loadedAttachments = [.. loadedData.Attachments];
		keyValues = null;
		hitboxSets = null;
		trace = null;
		version++;
	}

	internal static Material MaterialAt( string path ) => ResourceLibrary.Get( ResourceKind.Material, string.IsNullOrEmpty( path ) ? ErrorMaterial : path, Guid.Empty )?.Resource as Material;

	const string ErrorMaterial = "materials/error.vmat";

	Material SurfaceMaterial( int mesh, int surface )
	{
		if ( mesh < 0 || mesh >= data.Meshes.Count ) return null;
		var surfaces = data.Meshes[mesh].Surfaces;
		return surface >= 0 && surface < surfaces.Count ? MaterialAt( surfaces[surface].Material ) : null;
	}

	string IIModel.GetModelName() => Path;
	string IIModel.GetBaseModelName() => "";
	string IIModel.GetSkeletonName() => "";
	IIModel IIModel.GetBaseModel() => null;
	bool IIModel.IsTranslucent() => Draws().Any() && Draws().All( d => DrawFlags.IsTranslucent( d ) );
	bool IIModel.IsTranslucentTwoPass() => Draws().Any( d => DrawFlags.IsTranslucent( d ) ) && !Draws().All( d => DrawFlags.IsTranslucent( d ) );

	IEnumerable<Material> Draws()
	{
		for ( int m = 0; m < data.Meshes.Count; m++ )
			for ( int s = 0; s < data.Meshes[m].Surfaces.Count; s++ )
				yield return SurfaceMaterial( m, s );
	}
	bool IIModel.HasPhysics() => physics is not null;
	KeyValues3Node keyValues;

	IKeyValues3 IIModel.FindModelSubKey( string name )
	{
		if ( string.IsNullOrEmpty( name ) || (data.GameData.Count == 0 && data.BreakPieces.Count == 0) ) return null;
		lock ( this )
		{
			if ( keyValues is null )
			{
				keyValues = new KeyValues3Node();
				keyValues.SetTable();
				foreach ( var group in data.GameData.GroupBy( g => g.GameClass, StringComparer.OrdinalIgnoreCase ) )
				{
					keyValues.Member( group.Key, true ).CopyFrom( KeyValues3Node.From( group.First().Keys ) );
					var list = keyValues.Member( ListName( group.Key ), true );
					foreach ( var g in group ) list.Add().CopyFrom( KeyValues3Node.From( g.Keys ) );
				}

				AddBreakPieces( keyValues );
			}
			return keyValues.Member( name, false );
		}
	}

	// ModelDoc's own list names from before game data was generic, as Sandbox.ModelEditor.GameDataAttribute maps them.
	internal static string ListName( string gameClass ) => gameClass.ToLowerInvariant() switch
	{
		"particle" => "particles_list",
		"break_list_piece" => "break_list",
		"eye" => "eye_data_list",
		_ => $"{gameClass}_list",
	};

	// Embedded pieces are never made from source, so only external ones are listed.
	void AddBreakPieces( KeyValues3Node root )
	{
		var pieces = data.BreakPieces.Where( p => p.Kind == "External" && !string.IsNullOrEmpty( p.Model ) ).ToList();
		if ( pieces.Count == 0 ) return;

		var list = root.Member( "break_list", true );
		foreach ( var piece in pieces )
		{
			var node = list.Add();
			node.SetTable();
			node.Member( "piece_name", true ).SetString( piece.Name );
			node.Member( "model", true ).SetString( piece.Model );
			node.Member( "collision_tags", true ).SetString( piece.CollisionTags );
			node.Member( "is_essential_piece", true ).SetBool( piece.IsEssentialPiece );
			if ( piece.Offset is { } offset )
			{
				var v = node.Member( "offset", true );
				v.SetArray();
				v.Add().SetDouble( offset.X );
				v.Add().SetDouble( offset.Y );
				v.Add().SetDouble( offset.Z );
			}
			if ( piece.FadeTime is { } fade ) node.Member( "fadeTime", true ).SetDouble( fade );
			if ( piece.RandomSpawnChance is { } chance ) node.Member( "random_spawn_chance", true ).SetDouble( chance );
			if ( piece.PlacementBone is { } bone ) node.Member( "placementBone", true ).SetString( bone );
			if ( piece.PlacementAttachment is { } attachment ) node.Member( "placementAttachment", true ).SetString( attachment );
			if ( piece.ClientOnly is { } client ) node.Member( "clientonly", true ).SetBool( client );
		}
	}

	bool IIModel.GetAttachmentTransform( StringToken name, out Transform tx )
	{
		foreach ( var a in attachments )
		{
			if ( new StringToken( a.Name ) != name ) continue;
			tx = AttachmentTransform( a );
			return true;
		}

		tx = Transform.Zero;
		return false;
	}

	Transform AttachmentTransform( ModelAttachment a )
	{
		var m = a.Transform;
		if ( a.ParentBone.Length > 0 && BoneIndex( a.ParentBone ) is int b and >= 0 ) m *= data.Bones[b].BindPose;
		return ToTransform( m );
	}

	string IIModel.GetAttachmentNameFromIndex( int index ) => index >= 0 && index < attachments.Length ? attachments[index].Name : null;
	int IIModel.GetNumAttachments() => attachments.Length;
	ICAttachment IIModel.GetAttachment( int index ) => index >= 0 && index < attachments.Length ? new Attachment( attachments[index], ToTransform( attachments[index].Transform ) ) : null;

	int IIModel.GetBodyPartForName( string pName )
	{
		for ( int i = 0; i < data.BodyGroups.Count; i++ )
			if ( string.Equals( data.BodyGroups[i].Name, pName, StringComparison.OrdinalIgnoreCase ) ) return i;
		return -1;
	}

	string IIModel.GetBodyPartName( int nPart ) => nPart >= 0 && nPart < data.BodyGroups.Count ? data.BodyGroups[nPart].Name : null;
	int IIModel.GetNumBodyParts() => data.BodyGroups.Count;
	int IIModel.GetNumBodyPartMeshes( int nPart ) => nPart >= 0 && nPart < data.BodyGroups.Count ? data.BodyGroups[nPart].Choices.Count : 0;

	ulong IIModel.GetBodyPartMask( int nPart )
	{
		if ( nPart < 0 || nPart >= layout.PartChoiceMasks.Count ) return 0;
		ulong mask = 0;
		foreach ( var c in layout.PartChoiceMasks[nPart] ) mask |= c;
		return mask;
	}

	ulong IIModel.GetBodyPartMeshMask( int nPart, int nMesh ) => nPart >= 0 && nPart < layout.PartChoiceMasks.Count && nMesh >= 0 && nMesh < layout.PartChoiceMasks[nPart].Length ? layout.PartChoiceMasks[nPart][nMesh] : 0;

	int IIModel.FindMeshIndexForMask( int nPart, ulong nMask )
	{
		if ( nPart < 0 || nPart >= layout.PartChoiceMasks.Count ) return -1;
		var choices = layout.PartChoiceMasks[nPart];
		for ( int i = 0; i < choices.Length; i++ )
			if ( (choices[i] & nMask) != 0 ) return i;
		return -1;
	}

	string IIModel.GetBodyPartMeshName( int nPart, int nMesh ) => nPart >= 0 && nPart < data.BodyGroups.Count && nMesh >= 0 && nMesh < data.BodyGroups[nPart].Choices.Count ? data.BodyGroups[nPart].Choices[nMesh].Name : "";

	int IIModel.GetNumMeshGroups() => layout.MeshGroupNames.Count;
	ulong IIModel.GetDefaultMeshGroupMask() => layout.DefaultMask;
	ulong IIModel.GetMeshGroupMaskForMesh( int iMesh ) => iMesh >= 0 && iMesh < layout.MeshMasks.Length ? layout.MeshMasks[iMesh] : 0;

	int IIModel.GetNumMaterialGroups() => layout.MaterialGroups.Count;
	string IIModel.GetMaterialGroupName( int iGroup ) => iGroup >= 0 && iGroup < layout.MaterialGroups.Count ? layout.MaterialGroups[iGroup] : null;
	int IIModel.GetMaterialGroupIndex( StringToken nGroup ) => layout.GroupIndex( n => new StringToken( n ) == nGroup );
	int IIModel.GetNumMaterialsInGroup( int iGroup ) => iGroup >= 0 && iGroup < layout.GroupMaterials.Count ? layout.GroupMaterials[iGroup].Length : 0;
	IIMaterial IIModel.GetMaterialInGroup( int iGroup, int iIndex ) => iGroup >= 0 && iGroup < layout.GroupMaterials.Count && iIndex >= 0 && iIndex < layout.GroupMaterials[iGroup].Length ? MaterialAt( layout.GroupMaterials[iGroup][iIndex] ) : null;
	int IIModel.GetMaterialIndexCount() => layout.GroupMaterials[0].Length;
	IIMaterial IIModel.GetMaterialByIndex( int index ) => index >= 0 && index < layout.GroupMaterials[0].Length ? MaterialAt( layout.GroupMaterials[0][index] ) : null;

	int IIModel.GetNumMeshes() => data.Meshes.Count;
	int IIModel.GetNumSceneObjects( int iMesh ) => iMesh >= 0 && iMesh < data.Meshes.Count && data.Meshes[iMesh].Surfaces.Count > 0 ? 1 : 0;
	int IIModel.GetNumDrawCalls( int iMesh, int nSceneObject ) => iMesh >= 0 && iMesh < data.Meshes.Count && nSceneObject == 0 ? data.Meshes[iMesh].Surfaces.Count : 0;
	IIMaterial IIModel.GetMaterial( int iMesh, int nSceneObject, int nDrawCall ) => nSceneObject == 0 ? SurfaceMaterial( iMesh, nDrawCall ) : null;
	IIMaterial IIModel.GetDrawCallMaterial( int iMesh, int iDrawCall ) => SurfaceMaterial( iMesh, iDrawCall );
	int IIModel.GetDrawCallFlags( int iMesh, int nSceneObject, int nDrawCall ) => nSceneObject == 0 ? DrawFlags.Of( SurfaceMaterial( iMesh, nDrawCall ) ) : 0;

	void IIModel.GetSceneObjectBounds( int iMesh, int nSceneObject, out Vector3 mins, out Vector3 maxs )
	{
		var bounds = iMesh >= 0 && iMesh < data.Meshes.Count && nSceneObject == 0 ? MeshBounds( iMesh ) : default;
		(mins, maxs) = (bounds.Mins, bounds.Maxs);
	}
	string IIModel.GetMeshName( int iMesh ) => iMesh >= 0 && iMesh < data.Meshes.Count ? data.Meshes[iMesh].Name : "";
	bool IIModel.HasSceneObjects() => data.HasRenderGeometry;

	void IIModel.GetTotalMeshCounts( out int totalVertices, out int totalTriangles, out int totalDrawCalls )
	{
		totalVertices = totalTriangles = totalDrawCalls = 0;
		foreach ( var mesh in data.Meshes )
			foreach ( var s in mesh.Surfaces )
			{
				totalVertices += s.Geometry.Positions.Length;
				totalTriangles += s.Geometry.Indices.Length / 3;
				totalDrawCalls++;
			}
	}

	void IIModel.GetMeshInfo( int iMesh, out int vertexCount, out int triangleCount, out int drawCallCount, out int lodMask, out int translucencyType, out Vector3 boundsMin, out Vector3 boundsMax )
	{
		vertexCount = triangleCount = drawCallCount = lodMask = translucencyType = 0;
		boundsMin = boundsMax = default;
		if ( iMesh < 0 || iMesh >= data.Meshes.Count ) return;

		var bounds = MeshBounds( iMesh );
		foreach ( var s in data.Meshes[iMesh].Surfaces )
		{
			vertexCount += s.Geometry.Positions.Length;
			triangleCount += s.Geometry.Indices.Length / 3;
			drawCallCount++;
		}
		lodMask = layout.MeshLods[iMesh];
		boundsMin = bounds.Mins;
		boundsMax = bounds.Maxs;
	}

	void IIModel.GetDrawCallInfo( int iMesh, int iDrawCall, out int vertexCount, out int indexCount, out int primitiveType, out float uvDensity, out int instanceCount, out int alphaBlended, out int startIndex, out int baseVertex )
	{
		vertexCount = indexCount = primitiveType = instanceCount = alphaBlended = startIndex = baseVertex = 0;
		uvDensity = 0;
		if ( iMesh < 0 || iMesh >= data.Meshes.Count ) return;
		var surfaces = data.Meshes[iMesh].Surfaces;
		if ( iDrawCall < 0 || iDrawCall >= surfaces.Count ) return;

		vertexCount = surfaces[iDrawCall].Geometry.Positions.Length;
		indexCount = surfaces[iDrawCall].Geometry.Indices.Length;
		uvDensity = Content.ModelFiles.UvDensity( surfaces[iDrawCall].Geometry, indexCount - indexCount % 3 );
		primitiveType = (int)Graphics.PrimitiveType.Triangles;
		instanceCount = 1;
		alphaBlended = DrawFlags.IsTranslucent( SurfaceMaterial( iMesh, iDrawCall ) ) ? 1 : 0;
	}

	// Asked for each mesh again by each scene object made of the model: kept for the data it was found from
	sealed record BoundsOf( ModelData Data, BBox[] Meshes );
	BoundsOf meshBounds;

	public BBox MeshBounds( int mesh )
	{
		var d = data;
		if ( meshBounds is not { } kept || kept.Data != d ) meshBounds = kept = new BoundsOf( d, [.. d.Meshes.Select( Bounds )] );
		return kept.Meshes[mesh];

		static BBox Bounds( ModelMesh mesh )
		{
			var any = false;
			N.Vector3 min = default, max = default;
			foreach ( var s in mesh.Surfaces )
				foreach ( var p in s.Geometry.Positions )
				{
					(min, max) = any ? (N.Vector3.Min( min, p ), N.Vector3.Max( max, p )) : (p, p);
					any = true;
				}
			return any ? new BBox( new Vector3( min.X, min.Y, min.Z ), new Vector3( max.X, max.Y, max.Z ) ) : default;
		}
	}

	public BBox Bounds => new( new Vector3( data.BoundsMin.X, data.BoundsMin.Y, data.BoundsMin.Z ), new Vector3( data.BoundsMax.X, data.BoundsMax.Y, data.BoundsMax.Z ) );

	BBox IIModel.GetMeshBounds() => Bounds;
	BBox IIModel.GetModelRenderBounds() => Bounds;
	BBox IIModel.GetPhysicsBounds() => physics?.Bounds ?? Bounds;

	int IIModel.ComputeMaxLODLevelUsedByModel() => data.Lods.Count <= 1 ? -1 : data.Lods.Count - 1;

	// ModelDoc's switch thresholds are screen-size fractions: a LOD is used once the model is smaller than its threshold
	int IIModel.LODLevelForScreenSize( float flScreenWidthInPixels, float scale )
	{
		if ( data.Lods.Count <= 1 ) return 0;
		var size = flScreenWidthInPixels * scale;
		int level = 0;
		for ( int i = 1; i < data.Lods.Count; i++ )
			if ( data.Lods[i].Threshold > 0 && size < data.Lods[i].Threshold ) level = i;
		return level;
	}

	int IIModel.GetLODSwitchDistanceCount() => data.Lods.Count;
	float IIModel.GetLODSwitchDistance( int index ) => index >= 0 && index < data.Lods.Count ? data.Lods[index].Threshold : 0;

	int? BoneIndex( string name )
	{
		for ( int i = 0; i < data.Bones.Count; i++ )
			if ( string.Equals( data.Bones[i].Name, name, StringComparison.OrdinalIgnoreCase ) ) return i;
		return null;
	}

	static Transform ToTransform( N.Matrix4x4 m ) => ModelPhysics.ToTransform( m );

	// Row vectors: local × parent = model.
	N.Matrix4x4 LocalBind( int bone )
	{
		var b = data.Bones[bone];
		if ( b.Parent < 0 || b.Parent >= data.Bones.Count || !N.Matrix4x4.Invert( data.Bones[b.Parent].BindPose, out var inverse ) ) return b.BindPose;
		return b.BindPose * inverse;
	}

	int IIModel.NumBones() => data.Bones.Count;
	int IIModel.FindBoneIndex( string name ) => BoneIndex( name ) ?? -1;

	int IIModel.FindBoneIndexByHash( uint name )
	{
		for ( int i = 0; name != 0 && i < data.Bones.Count; i++ )
			if ( new StringToken( data.Bones[i].Name ).Value == name ) return i;
		return -1;
	}

	bool IIModel.GetBoneRenderBounds( string boneName, out Vector3 center, out Vector3 size )
	{
		center = size = default;
		return ((Frtbox.Backend.Animation.IAnimatedModel)this).AnimationData?.TryGetBoneBox( boneName, out center, out size ) ?? false;
	}
	string IIModel.boneName( int iBone ) => iBone >= 0 && iBone < data.Bones.Count ? data.Bones[iBone].Name : null;
	int IIModel.boneParent( int iBone ) => iBone >= 0 && iBone < data.Bones.Count ? data.Bones[iBone].Parent : -1;
	Transform IIModel.GetBoneTransform( int iBone ) => iBone >= 0 && iBone < data.Bones.Count ? ToTransform( data.Bones[iBone].BindPose ) : Transform.Zero;
	Vector3 IIModel.bonePosParentSpace( int iBone ) => iBone >= 0 && iBone < data.Bones.Count ? ToTransform( LocalBind( iBone ) ).Position : default;
	Rotation IIModel.boneRotParentSpace( int iBone ) => iBone >= 0 && iBone < data.Bones.Count ? ToTransform( LocalBind( iBone ) ).Rotation : Rotation.Identity;
	NativeEngine.BoneFlags IIModel.boneFlags( int iBone ) => default;

	bool IIModel.HasSkinnedMeshes() => data.Bones.Count > 0 && data.Meshes.Any( m => m.Surfaces.Any( s => s.Geometry.BonesPerVertex > 0 ) );
	bool IIModel.HasAnimationDrivenFlexes() => false;
	int IIModel.NumFlexControllers() => MorphNames.Count;
	string IIModel.GetFlexControllerName( int nFlexController ) => (uint)nFlexController < (uint)MorphNames.Count ? MorphNames[nFlexController] : null;

	List<string> morphNames;
	int morphNamesFor = -1;

	List<string> MorphNames
	{
		get
		{
			lock ( morphLock )
			{
				if ( morphNamesFor != Version )
				{
					morphNames = Data.MorphNames();
					morphNamesFor = Version;
				}
				return morphNames;
			}
		}
	}

	readonly object morphLock = new();
	int IIModel.GetVisemeIndex( string viseme ) => -1;
	float IIModel.GetVisemeMorph( int viseme, int morph ) => 0;

	int IIModel.GetNumAnim() => data.Animations.Count;
	string IIModel.GetAnimationName( int nAnimation ) => nAnimation >= 0 && nAnimation < data.Animations.Count ? data.Animations[nAnimation].Name : null;
	int IIModel.GetNumWeightlists() => 0;
	string IIModel.GetWeightlistName( int nWeightlist ) => null;

	void IIModel.GetSequenceNames( ICUtlVectorString names )
	{
		if ( names is not Core.UtlVectorString list ) return;
		lock ( list.Items ) list.Items.AddRange( data.Animations.Where( a => !a.Hidden ).Select( a => a.Name ) );
	}

	string IIModel.GetAnimationGraphName() => "";

	ICPhysicsData IIModel.GetPhysicsContainer() => physics;

	ModelRayTrace trace;

	bool IIModel.MeshTrace( MeshTraceInput input, ref MeshTraceOutput output )
	{
		var t = trace;
		if ( t is null )
		{
			var vertices = new List<Vector3>();
			var indices = new List<int>();
			foreach ( var mesh in data.VisibleMeshes() )
				foreach ( var surface in data.Meshes[mesh].Surfaces )
				{
					var g = surface.Geometry;
					int first = vertices.Count;
					foreach ( var p in g.Positions ) vertices.Add( new Vector3( p.X, p.Y, p.Z ) );
					foreach ( var i in g.Indices ) indices.Add( first + i );
				}
			trace = t = new ModelRayTrace( [.. vertices], [.. indices] );
		}
		return t.Trace( input, ref output );
	}
	Frtbox.Backend.Physics.PhysicsAggregateDescription Frtbox.Backend.Physics.IAggregateSource.Physics => physics?.Aggregate;

	ModelHitBoxSet[] hitboxSets;

	ModelHitBoxSet[] HitboxSets()
	{
		lock ( this )
		{
			if ( hitboxSets is not null ) return hitboxSets;
			var boxes = data.Hitboxes.Select( h =>
			{
				var b = new BuilderHitBox( h.Set.Length > 0 ? h.Set : "default", h.Name );
				ICBuilderHitBox i = b;
				i.SetBoneName( h.ParentBone );
				i.SetSurface( h.SurfaceProperty );
				foreach ( var tag in h.Tags.Split( [' ', ','], StringSplitOptions.RemoveEmptyEntries ) ) i.AddTag( tag );
				var p0 = new Vector3( h.Point0.X, h.Point0.Y, h.Point0.Z );
				var p1 = new Vector3( h.Point1.X, h.Point1.Y, h.Point1.Z );
				switch ( h.Kind )
				{
					case "Sphere": i.SetSphere( p0, h.Radius ); break;
					case "Capsule": i.SetCapsule( p0, p1, h.Radius ); break;
					default: i.SetBox( Vector3.Min( p0, p1 ), Vector3.Max( p0, p1 ) ); break;
				}
				return b;
			} );
			return hitboxSets = [.. boxes.GroupBy( b => b.Set, StringComparer.OrdinalIgnoreCase ).Select( g => new ModelHitBoxSet( g.Key, [.. g.Select( ( h, i ) => new ModelHitBox( h, i ) )] ) )];
		}
	}

	int IIModel.GetHitboxSetCount( int nMesh ) => HitboxSets().Length;
	ICHitBoxSet IIModel.GetHitboxSetByIndex( int nIndex, int nMesh ) => HitboxSets() is var sets && nIndex >= 0 && nIndex < sets.Length ? sets[nIndex] : null;
	ICHitBoxSet IIModel.FindHitboxSetByName( string pName, int nMesh ) => HitboxSets().FirstOrDefault( s => string.Equals( s.Name, pName, StringComparison.OrdinalIgnoreCase ) );
	int IIModel.FindHitboxSetIndexByName( string pName, int nMesh ) => Array.FindIndex( HitboxSets(), s => string.Equals( s.Name, pName, StringComparison.OrdinalIgnoreCase ) );
	int IIModel.GetBoneIndexForHitbox( ICHitBox pHitBox ) => pHitBox is ModelHitBox h ? BoneIndex( h.Bone ) ?? -1 : -1;

	sealed class Attachment : NativeObject, ICAttachment
	{
		readonly ModelAttachment source;
		readonly Transform transform;

		public Attachment( ModelAttachment source, Transform local )
		{
			this.source = source;
			transform = local;
		}

		string ICAttachment.m_name { get => source.Name; set { } }
		byte ICAttachment.m_nInfluences { get => 1; set { } }
		bool ICAttachment.m_bIgnoreRotation { get => source.IgnoreRotation; set { } }
		string ICAttachment.GetInfluenceName( int index ) => index == 0 ? source.ParentBone : "";
		Vector3 ICAttachment.GetInfluenceOffset( int index ) => index == 0 ? transform.Position : default;
		Rotation ICAttachment.GetInfluenceRotation( int index ) => index == 0 ? transform.Rotation : Rotation.Identity;
	}
}

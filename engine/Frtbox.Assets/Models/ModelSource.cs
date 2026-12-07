using System.Numerics;
using Frtbox.Assets.KeyValues;
using Frtbox.Assets.Paths;

namespace Frtbox.Assets.Models;

public enum ModelNodeStatus
{
	Interpreted,
	Preserved,
	Unknown,
	// ModelDoc skips a disabled node and everything under it.
	Disabled,
}

public sealed class ModelDocNode
{
	public required string Class { get; init; }
	public required KVObject Properties { get; init; }
	public ModelDocNode? Parent { get; init; }
	public List<ModelDocNode> Children { get; } = [];
	public ModelNodeStatus Status { get; internal set; }

	public string? FromPrefab { get; init; }

	public string? Name => Properties.GetString( "name" ) is { Length: > 0 } name ? name : null;
	public bool Disabled => Properties.GetBool( "disabled" );
	public string? Note => Properties.GetString( "note" );

	public string Location
	{
		get
		{
			var self = Name is { } n ? $"{Class} \"{n}\"" : Class;
			return Parent is null ? self : $"{Parent.Location}/{self}";
		}
	}

	public IEnumerable<ModelDocNode> Descendants()
	{
		foreach ( var child in Children )
		{
			yield return child;
			foreach ( var d in child.Descendants() ) yield return d;
		}
	}

	public override string ToString() => Location;
}

public sealed class RenderMeshSource
{
	public required ModelDocNode Node { get; init; }
	public string Name { get; init; } = "";
	public string FileName { get; init; } = "";
	public float ImportScale { get; init; } = 1;
	public Vector3 ImportTranslation { get; init; }
	public Vector3 ImportRotation { get; init; }
	public MeshImportFilter Filter { get; init; } = MeshImportFilter.All;
	public string ParentBone { get; init; } = "";
	public MeshOriginAlignment AlignX { get; init; }
	public MeshOriginAlignment AlignY { get; init; }
	public MeshOriginAlignment AlignZ { get; init; }

	public string MaterialSearchPath { get; init; } = "";
}

public enum RenderPrimitiveKind { Box, Plane, Sphere, Cylinder, Mesh, Other }

public sealed class RenderPrimitiveSource
{
	public required ModelDocNode Node { get; init; }
	public RenderPrimitiveKind Kind { get; init; }
	public string Name { get; init; } = "";
	public string Material { get; init; } = "";
	public string ParentBone { get; init; } = "";
	public Vector3 Origin { get; init; }
	public Vector3 Angles { get; init; }
	public Vector3 Dimensions { get; init; }
	public float Width { get; init; }
	public float Height { get; init; }
	public float Radius { get; init; }
	public int SegmentsX { get; init; } = 1;
	public int SegmentsY { get; init; } = 1;
	public int SegmentsZ { get; init; } = 1;
	public float MaxU { get; init; } = 1;
	public float MaxV { get; init; } = 1;
	public bool Invert { get; init; }
	public InlineMeshSource? Mesh { get; init; }
}

public sealed record InlineMeshStream( string Name, string Type, int Components, float[] Values )
{
	public int Count => Components == 0 ? 0 : Values.Length / Components;
}

public readonly record struct InlineMeshFace( int Group, int[] Vertices );

// Values are as written, before ModelSource.Transform; polygons wind counter-clockwise seen from their front.
public sealed class InlineMeshSource
{
	public List<InlineMeshStream> VertexStreams { get; init; } = [];
	public List<InlineMeshStream> FaceVertexStreams { get; init; } = [];
	public List<string> FaceGroups { get; init; } = [];
	public List<InlineMeshFace> Faces { get; init; } = [];
	public string PhysicsHint { get; init; } = "";

	public InlineMeshStream? VertexStream( string name ) => VertexStreams.FirstOrDefault( x => x.Name == name );
	public InlineMeshStream? FaceVertexStream( string name ) => FaceVertexStreams.FirstOrDefault( x => x.Name == name );
}

public sealed class LodGroupSource
{
	public required ModelDocNode Node { get; init; }
	public float SwitchThreshold { get; init; }
	public List<string> Meshes { get; init; } = [];
}

public sealed record MaterialRemap( string From, string To );

public sealed class MaterialGroupSource
{
	public required ModelDocNode Node { get; init; }
	public string Name { get; init; } = "";
	public bool IsDefault { get; init; }
	public List<MaterialRemap> Remaps { get; init; } = [];
	public bool UseGlobalDefault { get; init; }
	public string GlobalDefaultMaterial { get; init; } = "";
}

public sealed class BodyGroupSource
{
	public required ModelDocNode Node { get; init; }
	public string Name { get; init; } = "";
	public bool HiddenInTools { get; init; }
	public List<BodyGroupChoiceSource> Choices { get; init; } = [];
}

public sealed class BodyGroupChoiceSource
{
	public required ModelDocNode Node { get; init; }
	public string Name { get; init; } = "";
	// Empty means "nothing".
	public List<string> Meshes { get; init; } = [];
}

public enum PhysicsShapeKind
{
	Box,
	Sphere,
	Capsule,
	Cylinder,
	Hull,
	HullFromFile,
	MeshFromFile,
	HullFromRender,
	MeshFromRender,
}

public sealed class PhysicsShapeSource
{
	public required ModelDocNode Node { get; init; }
	public PhysicsShapeKind Kind { get; init; }
	public string Name { get; init; } = "";
	public string ParentBone { get; init; } = "";
	public string SurfaceProperty { get; init; } = "";
	public string CollisionTags { get; init; } = "";
	public Vector3 Origin { get; init; }
	public Vector3 Angles { get; init; }
	public Vector3 Dimensions { get; init; }
	public float Radius { get; init; }
	public Vector3 Point0 { get; init; }
	public Vector3 Point1 { get; init; }
	public List<Vector3> HullVertices { get; init; } = [];

	public string FileName { get; init; } = "";
	public float ImportScale { get; init; } = 1;
	public MeshImportFilter Filter { get; init; } = MeshImportFilter.All;
	public string HullMode { get; init; } = "";
	// 0 means no limit.
	public int MaxHullVertices { get; init; }
	public float FaceMergeAngle { get; init; }
	public string OptimizationAlgorithm { get; init; } = "";
	public Vector3 OffsetOrigin { get; init; }
	public Vector3 OffsetAngles { get; init; }
}

public sealed class PhysicsBodySource
{
	public required ModelDocNode Node { get; init; }
	public string TargetBody { get; init; } = "";
	// 0 means use the computed mass.
	public float MassOverride { get; init; }
	public Vector3? MassCenterOverride { get; init; }
	public float InertiaScale { get; init; } = 1;
	public float LinearDamping { get; init; }
	public float AngularDamping { get; init; }
	public float GravityScale { get; init; } = 1;
}

// Under a mirrored Transform, an angle range [min, max] about a mirrored axis becomes [-max, -min].
public sealed class PhysicsJointSource
{
	public required ModelDocNode Node { get; init; }
	public string Kind { get; init; } = "";
	public string Name { get; init; } = "";
	public string ParentBody { get; init; } = "";
	public string ChildBody { get; init; } = "";
	public Vector3 AnchorOrigin { get; init; }
	public Vector3 AnchorAngles { get; init; }
	public bool CollisionEnabled { get; init; }
}

public sealed class AttachmentSource
{
	public required ModelDocNode Node { get; init; }
	public string Name { get; init; } = "";
	public string ParentBone { get; init; } = "";
	public Vector3 Origin { get; init; }
	public Vector3 Angles { get; init; }
	public float Weight { get; init; } = 1;
	public bool IgnoreRotation { get; init; }
	public List<AttachmentInfluenceSource> Influences { get; init; } = [];
}

public sealed record AttachmentInfluenceSource( string ParentBone, Vector3 Origin, Vector3 Angles, float Weight );

public sealed class BoneSource
{
	public required ModelDocNode Node { get; init; }
	public string Name { get; init; } = "";
	public string Parent { get; init; } = "";
	public Vector3 Origin { get; init; }
	public Vector3 Angles { get; init; }
	public bool DoNotDiscard { get; init; }
}

public sealed record SkeletonFileSource( ModelDocNode Node, string FileName, float ImportScale );

public sealed record BoneRename( ModelDocNode Node, string From, string To );

public sealed record BoneMarkupSource( ModelDocNode Node, string TargetBone, bool DoNotDiscard, bool IgnoreTranslation, bool IgnoreRotation );

public sealed class AnimationClipSource
{
	public required ModelDocNode Node { get; init; }
	public string Kind { get; init; } = "";
	public string Name { get; init; } = "";
	public string SourceFile { get; init; } = "";
	public int Take { get; init; }
	public int StartFrame { get; init; } = -1;
	public int EndFrame { get; init; } = -1;
	// -1 means the file's own rate.
	public float FrameRate { get; init; } = -1;
	public bool Looping { get; init; }
	public bool Delta { get; init; }
	public bool WorldSpace { get; init; }
	public bool Reverse { get; init; }
	public bool Hidden { get; init; }
	public float FadeInTime { get; init; }
	public float FadeOutTime { get; init; }
	public string ActivityName { get; init; } = "";
	public int ActivityWeight { get; init; } = 1;
	public string WeightList { get; init; } = "";
	public bool DisableCompression { get; init; }
	public List<ModelDocNode> Modifiers { get; init; } = [];
}

public sealed record ScaleAndMirrorModifier( ModelDocNode Node, float Scale, bool MirrorX, bool MirrorY, bool MirrorZ, bool SwapLeftAndRightBones, bool FlipBoneForward );

public sealed record GameDataSource( ModelDocNode Node, string GameClass, KVObject Keys );

public sealed class BreakPieceSource
{
	public required ModelDocNode Node { get; init; }
	public string Kind { get; init; } = "";
	public string Name { get; init; } = "";
	public string Model { get; init; } = "";
	public string CollisionTags { get; init; } = "";
	public bool IsEssentialPiece { get; init; }
	// A piece that doesn't give these takes the game's default.
	public Vector3? Offset { get; init; }
	public float? FadeTime { get; init; }
	public float? RandomSpawnChance { get; init; }
	public string? PlacementBone { get; init; }
	public string? PlacementAttachment { get; init; }
	public bool? ClientOnly { get; init; }
}

public sealed class HitboxSource
{
	public required ModelDocNode Node { get; init; }
	public string Kind { get; init; } = "";
	public string Set { get; init; } = "";
	public string Name { get; init; } = "";
	public string ParentBone { get; init; } = "";
	public Vector3 Point0 { get; init; }
	public Vector3 Point1 { get; init; }
	public float Radius { get; init; }
	public string Tags { get; init; } = "";
	public string SurfaceProperty { get; init; } = "";
}

public sealed record ModelPrefabDocument( string Path, string FullPath, Kv3Document Document );

// Typed lists are in model units (inches) after Transform; angles are Source [pitch, yaw, roll] in degrees after mirroring.
public sealed class ModelSource : SourceAsset
{
	public Kv3Document? Document { get; init; }

	public Dictionary<string, ModelPrefabDocument> PrefabDocuments { get; } = new( StringComparer.Ordinal );

	public Kv3Document? DocumentOf( ModelDocNode node ) =>
		node.FromPrefab is null ? Document : PrefabDocuments.GetValueOrDefault( AssetPath.Key( node.FromPrefab ) )?.Document;

	public string Format { get; init; } = "";

	public ModelDocNode? Root { get; internal set; }

	public ModelTransform Transform { get; internal set; } = ModelTransform.Identity;

	public string ModelArchetype { get; internal set; } = "";
	public string PrimaryAssociatedEntity { get; internal set; } = "";
	public string AnimationGraph { get; internal set; } = "";
	public string BaseModel { get; internal set; } = "";

	public List<RenderMeshSource> RenderMeshes { get; } = [];
	public List<RenderPrimitiveSource> RenderPrimitives { get; } = [];
	public List<LodGroupSource> Lods { get; } = [];
	public List<MaterialGroupSource> MaterialGroups { get; } = [];
	public List<BodyGroupSource> BodyGroups { get; } = [];
	public List<PhysicsShapeSource> PhysicsShapes { get; } = [];
	public List<PhysicsBodySource> PhysicsBodies { get; } = [];
	public List<PhysicsJointSource> PhysicsJoints { get; } = [];
	public List<AttachmentSource> Attachments { get; } = [];
	public List<BoneSource> Bones { get; } = [];
	public List<SkeletonFileSource> SkeletonFiles { get; } = [];
	public List<BoneRename> BoneRenames { get; } = [];
	public List<BoneMarkupSource> BoneMarkups { get; } = [];
	public List<AnimationClipSource> Animations { get; } = [];
	public List<ScaleAndMirrorModifier> ScaleAndMirror { get; } = [];
	public List<GameDataSource> GameData { get; } = [];
	public List<BreakPieceSource> BreakPieces { get; } = [];
	public List<HitboxSource> Hitboxes { get; } = [];

	public List<string> Prefabs { get; } = [];

	public string DefaultRootBone { get; internal set; } = "";

	public IEnumerable<ModelDocNode> AllNodes => Root is null ? [] : [Root, .. Root.Descendants()];
	public IEnumerable<ModelDocNode> UnknownNodes => AllNodes.Where( x => x.Status == ModelNodeStatus.Unknown );

	public MaterialGroupSource? DefaultMaterialGroup => MaterialGroups.FirstOrDefault( x => x.IsDefault );

	public float ModifierScale => Transform.Scale;

	bool HasSkeleton => Bones.Count > 0 || SkeletonFiles.Count > 0 || Animations.Count > 0;

	public List<MeshImportRequest> MeshImports( AssetRoots? roots = null )
	{
		var list = new List<MeshImportRequest>();
		var t = Transform;
		string? Full( string path ) => roots?.Resolve( path ) is { Found: true } r ? r.FullPath : null;

		// The core models s&box ships only compiled keep their .vmdl and draw a stand-in .obj of the same name beside the mesh file.
		string? MeshFull( string path )
		{
			var full = Full( path );
			var dot = path.LastIndexOf( '.' );
			if ( dot <= path.LastIndexOf( '/' ) ) return full;
			var extension = path[dot..];
			if ( full is not null && (extension.Equals( ".fbx", StringComparison.OrdinalIgnoreCase ) || extension.Equals( ".obj", StringComparison.OrdinalIgnoreCase )) ) return full;
			return Full( path[..dot] + ".obj" ) ?? full;
		}

		foreach ( var mesh in RenderMeshes )
		{
			var options = new MeshImportOptions
			{
				Scale = mesh.ImportScale * t.Scale,
				Translation = mesh.ImportTranslation * t.Scale,
				Rotation = mesh.ImportRotation,
				Filter = mesh.Filter,
				ImportSkinning = true,
				ParentBone = mesh.ParentBone,
				AlignX = mesh.AlignX,
				AlignY = mesh.AlignY,
				AlignZ = mesh.AlignZ,
				MirrorX = t.MirrorX,
				MirrorY = t.MirrorY,
				MirrorZ = t.MirrorZ,
			};
			list.Add( new MeshImportRequest( mesh.FileName, MeshFull( mesh.FileName ), MeshImportPurpose.Render, options, mesh.Node.Location ) );
		}

		foreach ( var shape in PhysicsShapes.Where( x => x.FileName.Length > 0 ) )
		{
			var options = new MeshImportOptions
			{
				Scale = shape.ImportScale * t.Scale,
				Translation = shape.OffsetOrigin * t.Scale,
				Rotation = shape.OffsetAngles,
				Filter = shape.Filter,
				ImportSkinning = HasSkeleton,
				ParentBone = shape.ParentBone,
				MirrorX = t.MirrorX,
				MirrorY = t.MirrorY,
				MirrorZ = t.MirrorZ,
			};
			list.Add( new MeshImportRequest( shape.FileName, MeshFull( shape.FileName ), MeshImportPurpose.Physics, options, shape.Node.Location ) );
		}

		foreach ( var clip in Animations.Where( x => x.SourceFile.Length > 0 ) )
		{
			var options = new MeshImportOptions { Scale = t.Scale, Take = clip.Take, StartFrame = clip.StartFrame, EndFrame = clip.EndFrame, MirrorX = t.MirrorX, MirrorY = t.MirrorY, MirrorZ = t.MirrorZ };
			list.Add( new MeshImportRequest( clip.SourceFile, Full( clip.SourceFile ), MeshImportPurpose.Animation, options, clip.Node.Location ) );
		}

		foreach ( var skeleton in SkeletonFiles )
		{
			var options = new MeshImportOptions { Scale = skeleton.ImportScale * t.Scale, MirrorX = t.MirrorX, MirrorY = t.MirrorY, MirrorZ = t.MirrorZ };
			list.Add( new MeshImportRequest( skeleton.FileName, Full( skeleton.FileName ), MeshImportPurpose.Skeleton, options, skeleton.Node.Location ) );
		}

		return list;
	}

	// A skin's from is the default material's path, so it remaps the default group's result; the first matching remap wins.
	public List<string> MaterialCandidates( string sourceMaterialName, RenderMeshSource? mesh = null, string? materialGroup = null )
	{
		var name = AssetPath.Normalize( sourceMaterialName );
		if ( !name.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) ) name += ".vmat";

		var defaults = DefaultCandidates( name, mesh );

		var skin = materialGroup is null ? null : MaterialGroups.FirstOrDefault( x => !x.IsDefault && string.Equals( x.Name, materialGroup, StringComparison.OrdinalIgnoreCase ) );
		if ( skin is not null )
		{
			foreach ( var remap in skin.Remaps )
				if ( defaults.Any( x => SamePath( remap.From, x ) ) ) return [AssetPath.Normalize( remap.To )];

			foreach ( var remap in skin.Remaps )
				if ( MaterialNameMatches( remap.From, name ) ) return [AssetPath.Normalize( remap.To )];
		}

		return defaults;
	}

	List<string> DefaultCandidates( string name, RenderMeshSource? mesh )
	{
		if ( DefaultMaterialGroup is { } def )
		{
			// Observed in s&box (measured while writing a Unity package importer for it): the global default replaces every material, remapped or not.
			if ( def is { UseGlobalDefault: true, GlobalDefaultMaterial.Length: > 0 } )
				return [AssetPath.Normalize( def.GlobalDefaultMaterial )];

			foreach ( var remap in def.Remaps )
				if ( MaterialNameMatches( remap.From, name ) ) return [AssetPath.Normalize( remap.To )];
		}

		var candidates = new List<string> { name };
		if ( mesh is not null )
		{
			var file = AssetPath.Directory( AssetPath.Normalize( mesh.FileName ) );
			var leaf = name[(name.LastIndexOf( '/' ) + 1)..];
			candidates.Add( AssetPath.Combine( file, leaf ) );
			if ( mesh.MaterialSearchPath.Length > 0 ) candidates.Add( AssetPath.Combine( mesh.MaterialSearchPath, leaf ) );
		}
		return [.. candidates.Distinct( StringComparer.OrdinalIgnoreCase )];
	}

	static bool SamePath( string a, string b ) => string.Equals( AssetPath.Normalize( a ), AssetPath.Normalize( b ), StringComparison.OrdinalIgnoreCase );

	static bool MaterialNameMatches( string from, string name )
	{
		var a = AssetPath.Normalize( from );
		if ( !a.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) ) a += ".vmat";
		if ( string.Equals( a, name, StringComparison.OrdinalIgnoreCase ) ) return true;

		// A remap written against the bare material name matches the same name under any folder, and vice versa.
		var leafA = a[(a.LastIndexOf( '/' ) + 1)..];
		var leafB = name[(name.LastIndexOf( '/' ) + 1)..];
		return (a.IndexOf( '/' ) < 0 || name.IndexOf( '/' ) < 0) && string.Equals( leafA, leafB, StringComparison.OrdinalIgnoreCase );
	}
}

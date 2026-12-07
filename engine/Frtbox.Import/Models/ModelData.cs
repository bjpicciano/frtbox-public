using System.Numerics;
using Frtbox.Import.Meshes;

namespace Frtbox.Import.Models;

public sealed class ModelSurface
{
	public required MeshSurface Geometry { get; init; }
	public string SourceMaterial { get; init; } = "";
	public string Material { get; init; } = "";
	public Dictionary<string, string> SkinMaterials { get; } = new( StringComparer.OrdinalIgnoreCase );

	public string MaterialFor( string? skin ) => skin is not null && SkinMaterials.TryGetValue( skin, out var m ) ? m : Material;
}

public sealed class ModelMesh
{
	public string Name { get; init; } = "";
	public List<ModelSurface> Surfaces { get; } = [];
	public string ParentBone { get; init; } = "";
}

public sealed record ModelLod( float Threshold, IReadOnlyList<int> Meshes );

public sealed record ModelBodyGroupChoice( string Name, IReadOnlyList<int> Meshes );

public sealed record ModelBodyGroup( string Name, bool HiddenInTools, IReadOnlyList<ModelBodyGroupChoice> Choices );

public sealed record ModelAttachment( string Name, string ParentBone, Matrix4x4 Transform, bool IgnoreRotation );

public enum CollisionShapeKind { Box, Sphere, Capsule, Cylinder, Hull, Mesh }

public sealed class CollisionShape
{
	public CollisionShapeKind Kind { get; init; }
	public string Name { get; init; } = "";
	public string SurfaceProperty { get; init; } = "";
	public string CollisionTags { get; init; } = "";
	public string ParentBone { get; init; } = "";
	public Matrix4x4 Transform { get; init; } = Matrix4x4.Identity;
	public Vector3 Size { get; init; }
	public float Radius { get; init; }
	public Vector3 Point0 { get; init; }
	public Vector3 Point1 { get; init; }
	public Vector3[] Points { get; init; } = [];
	public int[] Indices { get; init; } = [];
	public int MaxHullVertices { get; init; }
}

public enum ModelJointKind { Ball, Hinge, Fixed }

// A hinge turns about the frame's Z.
public sealed record ModelJoint( ModelJointKind Kind, string ParentBone, string ChildBone, Matrix4x4 Frame, float Swing, float TwistMin, float TwistMax, bool EnableCollision = false );

public sealed class ModelAnimation
{
	public string Name { get; init; } = "";
	public float FrameRate { get; init; }
	public int FrameCount { get; init; }
	public bool Looping { get; init; }
	public bool Delta { get; init; }
	public bool WorldSpace { get; init; }
	public bool Hidden { get; init; }
	public float FadeInTime { get; init; }
	public float FadeOutTime { get; init; }
	public string ActivityName { get; init; } = "";
	public int ActivityWeight { get; init; } = 1;
	public string WeightList { get; init; } = "";
	public List<BoneTrack> Tracks { get; init; } = [];
}

public sealed class ModelData
{
	public string Path { get; init; } = "";
	public bool IsError { get; set; }
	public bool Incomplete { get; set; }
	public List<ModelMesh> Meshes { get; } = [];
	// A mesh no LOD lists is drawn at every LOD.
	public List<ModelLod> Lods { get; } = [];
	public List<ModelBodyGroup> BodyGroups { get; } = [];
	public List<string> Skins { get; } = [];
	public List<ModelAttachment> Attachments { get; } = [];
	public List<MeshBone> Bones { get; } = [];
	public List<ModelAnimation> Animations { get; } = [];
	public List<CollisionShape> Collision { get; } = [];
	public List<ModelJoint> Joints { get; } = [];
	public List<Frtbox.Assets.Models.GameDataSource> GameData { get; } = [];
	public List<Frtbox.Assets.Models.BreakPieceSource> BreakPieces { get; } = [];
	public List<Frtbox.Assets.Models.HitboxSource> Hitboxes { get; } = [];
	public Vector3 BoundsMin { get; set; }
	public Vector3 BoundsMax { get; set; }
	public List<string> Warnings { get; } = [];
	public List<string> InputFiles { get; } = [];
	public List<string> MissingFiles { get; } = [];

	public bool HasRenderGeometry => Meshes.Any( m => m.Surfaces.Count > 0 );

	// None for a model without bones: nothing can weight its morphs, and a morph set would only cost its meshes their meshlets, static drawing and a skinning pass.
	public List<string> MorphNames() => Bones.Count == 0 ? [] : [.. Meshes.SelectMany( m => m.Surfaces ).SelectMany( s => s.Geometry.Morphs ).Select( m => m.Name ).Where( n => n.Length > 0 ).Distinct( StringComparer.Ordinal )];

	public IEnumerable<string> Materials => Meshes.SelectMany( m => m.Surfaces ).SelectMany( s => s.SkinMaterials.Values.Append( s.Material ) ).Where( x => x.Length > 0 ).Distinct( StringComparer.OrdinalIgnoreCase );

	public IEnumerable<int> VisibleMeshes( int lod = 0 )
	{
		var inLod = Lods.Count == 0 ? null : Lods[Math.Clamp( lod, 0, Lods.Count - 1 )].Meshes.ToHashSet();
		var anyLod = Lods.SelectMany( l => l.Meshes ).ToHashSet();
		var grouped = BodyGroups.SelectMany( g => g.Choices.SelectMany( c => c.Meshes ) ).ToHashSet();
		var chosen = BodyGroups.SelectMany( g => g.Choices.Count > 0 ? g.Choices[0].Meshes : [] ).ToHashSet();
		for ( int i = 0; i < Meshes.Count; i++ )
		{
			bool lodOk = inLod is null || inLod.Contains( i ) || !anyLod.Contains( i );
			bool groupOk = !grouped.Contains( i ) || chosen.Contains( i );
			if ( lodOk && groupOk ) yield return i;
		}
	}
}

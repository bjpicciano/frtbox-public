using System.Numerics;

namespace Frtbox.Import.Meshes;

public sealed class MeshSurface
{
	public string Material { get; set; } = "";

	public Vector3[] Positions { get; set; } = [];
	public Vector3[] Normals { get; set; } = [];

	// W is the bitangent sign as the shaders read it: w · cross( tangent, normal ) points down the texture (+V).
	public Vector4[] Tangents { get; set; } = [];

	// V runs down the image (0 at the top), as s&box samples textures.
	public List<Vector2[]> UVs { get; set; } = [];

	// Linear.
	public Vector4[] Colors { get; set; } = [];

	public int[] BoneIndices { get; set; } = [];
	public float[] BoneWeights { get; set; } = [];
	public int BonesPerVertex { get; set; }

	public int[] Indices { get; set; } = [];

	public List<MeshMorph> Morphs { get; set; } = [];

	public int VertexCount => Positions.Length;
	public int TriangleCount => Indices.Length / 3;

	public MeshSurface ShallowCopy() => (MeshSurface)MemberwiseClone();

	public MeshSurface Clone() => new()
	{
		Material = Material,
		Positions = (Vector3[])Positions.Clone(),
		Normals = (Vector3[])Normals.Clone(),
		Tangents = (Vector4[])Tangents.Clone(),
		UVs = [.. UVs.Select( x => (Vector2[])x.Clone() )],
		Colors = (Vector4[])Colors.Clone(),
		BoneIndices = (int[])BoneIndices.Clone(),
		BoneWeights = (float[])BoneWeights.Clone(),
		BonesPerVertex = BonesPerVertex,
		Indices = (int[])Indices.Clone(),
		Morphs = [.. Morphs.Select( x => x.Clone() )],
	};
}

// Normals are the morphed unit normal less the surface's, one per moved vertex.
public sealed class MeshMorph
{
	public string Name { get; set; } = "";
	public int[] Vertices { get; set; } = [];
	public Vector3[] Positions { get; set; } = [];
	public Vector3[] Normals { get; set; } = [];
	// An FBX channel's DeformPercent / 100; the engine's morphs start at 0.
	public float DefaultWeight { get; set; }

	public MeshMorph Clone() => new() { Name = Name, Vertices = (int[])Vertices.Clone(), Positions = (Vector3[])Positions.Clone(), Normals = (Vector3[])Normals.Clone(), DefaultWeight = DefaultWeight };
}

public sealed record MeshNode( string Name, int Parent, Matrix4x4 Local, Matrix4x4 World );

public sealed class MeshPart
{
	public string Name { get; set; } = "";
	public int Node { get; set; } = -1;
	public List<MeshSurface> Surfaces { get; set; } = [];
}

public sealed record MeshBone( string Name, int Parent, Matrix4x4 BindPose );

// An empty array means the channel doesn't move: the bone keeps its rest value.
public sealed class BoneTrack
{
	public string Bone { get; set; } = "";
	public Vector3[] Positions { get; set; } = [];
	public Quaternion[] Rotations { get; set; } = [];
	public Vector3[] Scales { get; set; } = [];
}

public sealed class AnimationTake
{
	public string Name { get; set; } = "";
	public float FrameRate { get; set; } = 30;
	public int FrameCount { get; set; }
	public List<BoneTrack> Tracks { get; set; } = [];
}

public sealed class MeshScene
{
	public List<MeshNode> Nodes { get; set; } = [];
	public List<MeshPart> Parts { get; set; } = [];
	public List<MeshBone> Bones { get; set; } = [];
	public int DeclaredTakes { get; set; }

	// File order, which is what an AnimFile's take counts.
	public List<AnimationTake> Takes { get; set; } = [];

	public double FileUnitMetres { get; set; } = 1;

	public List<string> Warnings { get; set; } = [];

	public bool Unreadable { get; set; }

	public IEnumerable<MeshSurface> Surfaces => Parts.SelectMany( x => x.Surfaces );

	public (Vector3 Min, Vector3 Max)? Bounds()
	{
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		bool any = false;
		foreach ( var s in Surfaces )
			foreach ( var p in s.Positions )
			{
				min = Vector3.Min( min, p );
				max = Vector3.Max( max, p );
				any = true;
			}
		return any ? (min, max) : null;
	}
}

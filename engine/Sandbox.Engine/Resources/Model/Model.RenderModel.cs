using Borealis.Source2.Models;
using System.Runtime.InteropServices;
using N = System.Numerics;

namespace Sandbox;

partial class Model
{
	ModelFile BuildRenderModel()
	{
		var info = MeshInfo;
		var built = BuilderMeshes;
		var bones = RenderBones( out var skeleton );

		var meshes = new ModelMesh[info.Meshes.Length];
		for ( int i = 0; i < meshes.Length; i++ )
		{
			var data = info.Meshes[i];
			var draws = new List<MeshDrawCall>( data.DrawCalls.Length );
			MeshVertexBuffer[] vertices;
			MeshIndexBuffer[] indices;
			MorphSet morphs = null;

			if ( built is not null )
			{
				(vertices, indices) = (uint)i < (uint)built.Length ? built[i].SnapshotRenderBuffers() : ([], []);
				morphs = (uint)i < (uint)built.Length ? built[i].RenderMorphs() : null;
				if ( vertices.Length > 0 && indices.Length > 0 )
				{
					for ( int d = 0; d < data.DrawCalls.Length; d++ )
					{
						// A mesh that set no ranges draws all its buffers
						var call = data.DrawCalls[d];
						var draw = Draw( call, call.BaseVertex, call.Vertices > 0 ? call.Vertices : vertices[0].Count, call.StartIndex );
						draws.Add( call.Indices > 0 ? draw : draw with { IndexCount = indices[0].Count } );
					}
				}
			}
			else
			{
				var allVertices = new List<Vertex>();
				var allIndices = new List<uint>();
				for ( int d = 0; d < data.DrawCalls.Length; d++ )
				{
					if ( !TryReadDrawCall( i, d, out var v, out var idx, out _ ) ) continue;
					draws.Add( Draw( data.DrawCalls[d], allVertices.Count, v.Length, allIndices.Count ) with { IndexCount = idx.Length, Primitive = PrimitiveKind.Triangles } );
					allVertices.AddRange( v );
					allIndices.AddRange( idx );
				}

				vertices = allVertices.Count > 0 ? [new MeshVertexBuffer( allVertices.Count, VertexStride, VertexFields, MemoryMarshal.AsBytes( CollectionsMarshal.AsSpan( allVertices ) ).ToArray() )] : [];
				indices = allIndices.Count > 0 ? [new MeshIndexBuffer( allIndices.Count, 4, MemoryMarshal.AsBytes( CollectionsMarshal.AsSpan( allIndices ) ).ToArray() )] : [];
			}

			var skinned = vertices.Any( x => x.Find( "BLENDINDICES" ) is not null );
			meshes[i] = new ModelMesh
			{
				Name = data.Name ?? $"mesh#{i}",
				Index = i,
				MeshGroupMask = data.MeshGroupMask,
				LodMask = (byte)data.LodMask,
				Mins = draws.Count > 0 ? data.BoundsMin : default,
				Maxs = draws.Count > 0 ? data.BoundsMax : default,
				VertexBuffers = vertices,
				IndexBuffers = indices,
				DrawCalls = draws,
				Bones = skinned ? bones : [],
				BoneWeightCount = 4,
				HasMorphs = morphs is not null,
				Morphs = morphs,
			};
		}

		var bounds = Bounds;
		var materialGroups = new List<MaterialGroup>();
		for ( int g = 0; g < MaterialGroupCount; g++ )
			materialGroups.Add( new MaterialGroup( GetMaterialGroupName( g ), GetMaterials( g ).Select( x => x?.ResourcePath ).ToArray() ) );

		return new ModelFile( meshes )
		{
			Name = Name,
			LodCount = Math.Max( info.LodCount, 1 ),
			LodSwitchDistances = info.LodSwitchDistances ?? [],
			MeshGroups = [],
			DefaultMeshGroupMask = Parts.DefaultMask,
			BodyGroups = Parts.All.Select( x => new BodyGroup( x.Name, x.Choices.Select( c => c.Mask ).ToArray() ) ).ToArray(),
			MaterialGroups = materialGroups,
			Skeleton = skeleton,
			Mins = bounds.Mins,
			Maxs = bounds.Maxs,
		};
	}

	static MeshDrawCall Draw( ModelMeshInfo.DrawCallData draw, int baseVertex, int vertexCount, int startIndex ) => new()
	{
		Primitive = (PrimitiveKind)draw.PrimitiveType,
		BaseVertex = baseVertex,
		VertexCount = vertexCount,
		StartIndex = startIndex,
		IndexCount = draw.Indices,
		InstanceCount = draw.InstanceCount,
		UvDensity = draw.UvDensity,
		Tint = N.Vector3.One,
		Material = draw.Material?.ResourcePath,
		VertexBuffers = [(0, 0)],
		IndexBuffer = (0, 0),
		CullDataIndex = -1,
	};

	MeshBone[] RenderBones( out ModelSkeleton skeleton )
	{
		var all = Bones.AllBones;
		var meshBones = new MeshBone[all.Count];
		var modelSpace = new Transform[all.Count];
		for ( int i = 0; i < all.Count; i++ )
		{
			var bone = all[i];
			modelSpace[i] = bone.Parent is { } parent && parent.Index < i ? modelSpace[parent.Index].ToWorld( bone.LocalTransform ) : bone.LocalTransform;
			var pose = N.Matrix4x4.CreateScale( modelSpace[i].Scale ) * N.Matrix4x4.CreateFromQuaternion( modelSpace[i].Rotation ) * N.Matrix4x4.CreateTranslation( modelSpace[i].Position );
			N.Matrix4x4.Invert( pose, out var inverse );
			meshBones[i] = new MeshBone( bone.Name, bone.Parent?.Name, inverse );
		}

		skeleton = new ModelSkeleton
		{
			Names = all.Select( x => x.Name ).ToArray(),
			Parents = all.Select( x => x.Parent?.Index ?? -1 ).ToArray(),
			Flags = new uint[all.Count],
			Spheres = new float[all.Count],
			Positions = all.Select( x => (N.Vector3)x.LocalTransform.Position ).ToArray(),
			Rotations = all.Select( x => (N.Quaternion)x.LocalTransform.Rotation ).ToArray(),
		};
		return meshBones;
	}

	static readonly int VertexStride = Marshal.SizeOf<Vertex>();

	// Vertex's fields, as Mesh's vertex buffers name them
	static readonly VertexField[] VertexFields =
	[
		new( "position", 0, ColorFormat.R32G32B32_FLOAT, (int)Marshal.OffsetOf<Vertex>( nameof( Vertex.Position ) ), 0, false, 0 ),
		new( "color", 0, ColorFormat.R8G8B8A8_UNORM, (int)Marshal.OffsetOf<Vertex>( nameof( Vertex.Color ) ), 0, false, 0 ),
		new( "normal", 0, ColorFormat.R32G32B32_FLOAT, (int)Marshal.OffsetOf<Vertex>( nameof( Vertex.Normal ) ), 0, false, 0 ),
		new( "texcoord", 0, ColorFormat.R32G32B32A32_FLOAT, (int)Marshal.OffsetOf<Vertex>( nameof( Vertex.TexCoord0 ) ), 0, false, 0 ),
		new( "texcoord", 1, ColorFormat.R32G32B32A32_FLOAT, (int)Marshal.OffsetOf<Vertex>( nameof( Vertex.TexCoord1 ) ), 0, false, 0 ),
		new( "tangent", 0, ColorFormat.R32G32B32A32_FLOAT, (int)Marshal.OffsetOf<Vertex>( nameof( Vertex.Tangent ) ), 0, false, 0 ),
	];
}

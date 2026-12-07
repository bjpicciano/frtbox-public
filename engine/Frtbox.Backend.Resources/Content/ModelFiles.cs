#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using N = System.Numerics;
using System.Runtime.InteropServices;
using Borealis.Source2.Models;
using Frtbox.Import.Models;
using SourceMesh = Frtbox.Import.Models.ModelMesh;
using DrawMesh = Borealis.Source2.Models.ModelMesh;

namespace Frtbox.Backend.Resources.Content;

// No conversion: the importer's space, units, winding and tangent signs are the renderer's.
internal static class ModelFiles
{
	public const string DefaultMeshGroup = "default";

	public static ModelFile Build( ModelData data )
	{
		var (meshGroups, meshGroupMasks, defaultMask) = MeshGroups( data );
		var lodMasks = LodMasks( data );
		var skeleton = Skeleton( data );
		var meshBones = data.Bones.Select( b => new MeshBone( b.Name, b.Parent >= 0 && b.Parent < data.Bones.Count ? data.Bones[b.Parent].Name : "", Inverse( b.BindPose ) ) ).ToArray();

		var meshes = new List<DrawMesh>();
		for ( int m = 0; m < data.Meshes.Count; m++ )
			meshes.Add( Mesh( data.Meshes[m], m, meshGroupMasks[m], lodMasks[m], meshBones, withMorphs: data.Bones.Count > 0 ) );

		var (mins, maxs) = data.BoundsMin == data.BoundsMax && meshes.Count > 0
			? (meshes.Select( x => x.Mins ).Aggregate( N.Vector3.Min ), meshes.Select( x => x.Maxs ).Aggregate( N.Vector3.Max ))
			: (data.BoundsMin, data.BoundsMax);

		var flags = ModelFlags.ModelDoc;
		if ( meshes.Any( x => x.IsSkinned ) ) flags |= ModelFlags.HasSkinnedMeshes;
		return new ModelFile( meshes )
		{
			Name = data.Path,
			Flags = flags,
			LodSwitchDistances = data.Lods.Count > 0 ? [.. data.Lods.Select( l => l.Threshold )] : [],
			LodCount = Math.Max( 1, data.Lods.Count ),
			MeshGroups = meshGroups,
			DefaultMeshGroupMask = defaultMask,
			BodyGroups = ModelFile.BodyGroupsOf( meshGroups, meshes ),
			MaterialGroups = MaterialGroups( data ),
			Skeleton = skeleton,
			Mins = mins,
			Maxs = maxs,
			KeyValues = "",
			HasAnimation = data.Animations.Count > 0,
			HasPhysics = data.Collision.Count > 0,
		};
	}

	static (List<string> Names, ulong[] Masks, ulong Default) MeshGroups( ModelData data )
	{
		var names = new List<string> { DefaultMeshGroup };
		var masks = new ulong[data.Meshes.Count];
		ulong defaults = 1;
		foreach ( var group in data.BodyGroups )
		{
			for ( int c = 0; c < group.Choices.Count && names.Count < 64; c++ )
			{
				var bit = 1ul << names.Count;
				names.Add( $"{group.Name}_@{c}" );
				if ( c == 0 ) defaults |= bit;
				foreach ( var m in group.Choices[c].Meshes )
					if ( (uint)m < (uint)masks.Length ) masks[m] |= bit;
			}
		}
		for ( int m = 0; m < masks.Length; m++ )
			if ( masks[m] == 0 ) masks[m] = 1;
		return (names, masks, defaults);
	}

	static byte[] LodMasks( ModelData data )
	{
		var masks = new byte[data.Meshes.Count];
		for ( int l = 0; l < Math.Min( data.Lods.Count, 8 ); l++ )
			foreach ( var m in data.Lods[l].Meshes )
				if ( (uint)m < (uint)masks.Length ) masks[m] |= (byte)( 1 << l );
		for ( int m = 0; m < masks.Length; m++ )
			if ( masks[m] == 0 ) masks[m] = 0xFF;
		return masks;
	}

	static List<MaterialGroup> MaterialGroups( ModelData data )
	{
		if ( data.Skins.Count == 0 ) return [];
		var surfaces = data.Meshes.SelectMany( m => m.Surfaces ).ToList();
		var defaults = surfaces.Select( s => s.Material ).Where( m => m.Length > 0 ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
		var groups = new List<MaterialGroup> { new( "default", defaults ) };
		foreach ( var skin in data.Skins )
		{
			var replaced = defaults.Select( material => surfaces.FirstOrDefault( s => string.Equals( s.Material, material, StringComparison.OrdinalIgnoreCase ) && s.SkinMaterials.ContainsKey( skin ) ) is { } surface ? surface.SkinMaterials[skin] : material ).ToList();
			groups.Add( new MaterialGroup( skin, replaced ) );
		}
		return groups;
	}

	static ModelSkeleton Skeleton( ModelData data )
	{
		var positions = new N.Vector3[data.Bones.Count];
		var rotations = new N.Quaternion[data.Bones.Count];
		for ( int i = 0; i < data.Bones.Count; i++ )
		{
			var bone = data.Bones[i];
			var local = bone.Parent >= 0 && bone.Parent < data.Bones.Count ? bone.BindPose * Inverse( data.Bones[bone.Parent].BindPose ) : bone.BindPose;
			if ( !N.Matrix4x4.Decompose( local, out _, out var rotation, out var translation ) )
			{
				rotation = N.Quaternion.Identity;
				translation = local.Translation;
			}
			positions[i] = translation;
			rotations[i] = N.Quaternion.Normalize( rotation );
		}
		return new ModelSkeleton
		{
			Names = [.. data.Bones.Select( b => b.Name )],
			Parents = [.. data.Bones.Select( b => b.Parent )],
			Flags = new uint[data.Bones.Count],
			Spheres = new float[data.Bones.Count],
			Positions = positions,
			Rotations = rotations,
		};
	}

	static N.Matrix4x4 Inverse( N.Matrix4x4 m ) => N.Matrix4x4.Invert( m, out var inverse ) ? inverse : N.Matrix4x4.Identity;

	static DrawMesh Mesh( SourceMesh source, int index, ulong meshGroupMask, byte lodMask, MeshBone[] bones, bool withMorphs )
	{
		var surfaces = source.Surfaces.Where( s => s.Geometry.VertexCount > 0 && s.Geometry.Indices.Length >= 3 ).ToList();
		int uvSets = Math.Max( 1, surfaces.Count == 0 ? 1 : surfaces.Max( s => s.Geometry.UVs.Count ) );
		bool colors = surfaces.Any( s => s.Geometry.Colors.Length == s.Geometry.VertexCount );
		bool skinned = bones.Length > 0 && surfaces.Any( s => s.Geometry.BonesPerVertex > 0 && s.Geometry.BoneIndices.Length == s.Geometry.VertexCount * s.Geometry.BonesPerVertex );
		bool wideBones = bones.Length > 256;

		var fields = new List<VertexField>();
		int stride = 0;
		int Add( string semantic, int semanticIndex, ColorFormat format, int size )
		{
			fields.Add( new VertexField( semantic, semanticIndex, format, stride, 0, false, 0 ) );
			stride += size;
			return stride - size;
		}
		int position = Add( "POSITION", 0, ColorFormat.R32G32B32_FLOAT, 12 );
		int normal = Add( "NORMAL", 0, ColorFormat.R32G32B32_FLOAT, 12 );
		int tangent = Add( "TANGENT", 0, ColorFormat.R32G32B32A32_FLOAT, 16 );
		var uv = new int[uvSets];
		for ( int u = 0; u < uvSets; u++ ) uv[u] = Add( "TEXCOORD", u, ColorFormat.R32G32_FLOAT, 8 );
		int color = colors ? Add( "COLOR", 0, ColorFormat.R32G32B32A32_FLOAT, 16 ) : -1;
		int boneIndices = skinned ? ( wideBones ? Add( "BLENDINDICES", 0, ColorFormat.R16G16B16A16_UINT, 8 ) : Add( "BLENDINDICES", 0, ColorFormat.R8G8B8A8_UINT, 4 ) ) : -1;
		int boneWeights = skinned ? Add( "BLENDWEIGHT", 0, ColorFormat.R8G8B8A8_UNORM, 4 ) : -1;

		int vertexCount = surfaces.Sum( s => s.Geometry.VertexCount );
		int indexCount = surfaces.Sum( s => s.Geometry.Indices.Length - s.Geometry.Indices.Length % 3 );

		// Remade from the surfaces when the renderer asks again after releasing them (ModelFile.ReleaseBuffers), so no interleaved copy lives beside them.
		byte[] VertexBytes()
		{
			var bytes = new byte[vertexCount * stride];
			int first = 0;
			foreach ( var surface in surfaces )
			{
				var g = surface.Geometry;
				int n = g.VertexCount;
				for ( int v = 0; v < n; v++ )
				{
					var at = bytes.AsSpan( ( first + v ) * stride );
					Write( at[position..], g.Positions[v] );
					Write( at[normal..], g.Normals.Length == n ? g.Normals[v] : N.Vector3.UnitZ );
					Write( at[tangent..], g.Tangents.Length == n ? g.Tangents[v] : new N.Vector4( 1, 0, 0, 1 ) );
					for ( int u = 0; u < uvSets; u++ ) Write( at[uv[u]..], u < g.UVs.Count && g.UVs[u].Length == n ? g.UVs[u][v] : default );
					if ( color >= 0 ) Write( at[color..], g.Colors.Length == n ? g.Colors[v] : N.Vector4.One );
					if ( skinned ) Skin( g, v, at, boneIndices, boneWeights, wideBones, bones.Length );
				}
				first += n;
			}
			return bytes;
		}

		byte[] IndexBytes()
		{
			var bytes = new byte[indexCount * 4];
			var indices = MemoryMarshal.Cast<byte, uint>( bytes.AsSpan() );
			int first = 0, firstIndex = 0;
			foreach ( var surface in surfaces )
			{
				var g = surface.Geometry;
				int count = g.Indices.Length - g.Indices.Length % 3;
				for ( int i = 0; i < count; i++ ) indices[firstIndex + i] = (uint)g.Indices[i];
				first += g.VertexCount;
				firstIndex += count;
			}
			return bytes;
		}

		var draws = new List<MeshDrawCall>();
		var mins = new N.Vector3( float.MaxValue );
		var maxs = new N.Vector3( float.MinValue );
		var morphs = new Dictionary<string, List<MorphVertexDelta>>( StringComparer.Ordinal );
		int firstVertex = 0, firstIndex = 0;
		foreach ( var surface in surfaces )
		{
			var g = surface.Geometry;
			int n = g.VertexCount;
			foreach ( var morph in withMorphs ? g.Morphs : [] )
			{
				if ( !morphs.TryGetValue( morph.Name, out var deltas ) ) morphs[morph.Name] = deltas = [];
				for ( int k = 0; k < morph.Vertices.Length; k++ )
					if ( (uint)morph.Vertices[k] < (uint)n ) deltas.Add( new MorphVertexDelta( firstVertex + morph.Vertices[k], morph.Positions[k], k < morph.Normals.Length ? morph.Normals[k] : default ) );
			}
			for ( int v = 0; v < n; v++ )
			{
				mins = N.Vector3.Min( mins, g.Positions[v] );
				maxs = N.Vector3.Max( maxs, g.Positions[v] );
			}

			int count = g.Indices.Length - g.Indices.Length % 3;
			draws.Add( new MeshDrawCall
			{
				Primitive = PrimitiveKind.Triangles,
				BaseVertex = firstVertex,
				VertexCount = n,
				StartIndex = firstIndex,
				IndexCount = count,
				Material = surface.Material,
				VertexBuffers = [(0, 0)],
				IndexBuffer = (0, 0),
				Tint = N.Vector3.One,
				CullDataIndex = -1,
				UvDensity = UvDensity( g, count ),
			} );
			firstVertex += n;
			firstIndex += count;
		}
		if ( vertexCount == 0 ) mins = maxs = N.Vector3.Zero;
		// Laid out as a mesh built in code lays its morphs out: the renderer morphs both alike (null when the atlas can't hold them)
		var morphSet = MorphSet.FromDeltas( vertexCount, [.. morphs.Select( x => (x.Key, x.Value.ToArray()) )] );

		return new DrawMesh
		{
			Name = source.Name.Length > 0 ? source.Name : $"mesh{index}",
			Index = index,
			MeshGroupMask = meshGroupMask,
			LodMask = lodMask,
			Mins = mins,
			Maxs = maxs,
			VertexBuffers = [new MeshVertexBuffer( vertexCount, stride, [.. fields], VertexBytes() ) { Again = VertexBytes }],
			IndexBuffers = [new MeshIndexBuffer( indexCount, 4, IndexBytes() ) { Again = IndexBytes }],
			DrawCalls = draws,
			Bones = skinned ? bones : [],
			BoneWeightCount = skinned ? 4 : 0,
			HasMorphs = morphSet is not null,
			Morphs = morphSet,
		};
	}

	// PolygonMesh's measure, which the renderer streams a draw's mips by: world units per unit of the first UV set, the 20th percentile over its triangles
	internal static float UvDensity( Frtbox.Import.Meshes.MeshSurface g, int count )
	{
		if ( g.UVs.Count == 0 || g.UVs[0].Length != g.VertexCount ) return 0;
		var uvs = g.UVs[0];
		var densities = new List<float>( count / 3 );
		for ( int i = 0; i < count; i += 3 )
		{
			int a = g.Indices[i], b = g.Indices[i + 1], c = g.Indices[i + 2];
			if ( (uint)a >= (uint)uvs.Length || (uint)b >= (uint)uvs.Length || (uint)c >= (uint)uvs.Length ) continue;
			var area = N.Vector3.Cross( g.Positions[b] - g.Positions[a], g.Positions[c] - g.Positions[a] ).Length() * 0.5f;
			var ab = uvs[b] - uvs[a];
			var ac = uvs[c] - uvs[a];
			var areaUv = MathF.Abs( ab.X * ac.Y - ab.Y * ac.X ) * 0.5f;
			if ( area > 1e-4f && areaUv > 0 ) densities.Add( MathF.Sqrt( area / areaUv ) );
		}
		if ( densities.Count == 0 ) return 0;
		densities.Sort();
		return densities[2 * (densities.Count - 1) / 10];
	}

	static void Skin( Frtbox.Import.Meshes.MeshSurface g, int v, Span<byte> at, int indexOffset, int weightOffset, bool wide, int boneCount )
	{
		int k = g.BonesPerVertex;
		Span<(int Bone, float Weight)> influences = stackalloc (int, float)[Math.Max( k, 4 )];
		int used = 0;
		if ( k > 0 && g.BoneIndices.Length == g.VertexCount * k && g.BoneWeights.Length == g.BoneIndices.Length )
		{
			for ( int i = 0; i < k; i++ )
			{
				int bone = g.BoneIndices[v * k + i];
				float weight = g.BoneWeights[v * k + i];
				if ( weight > 0 && (uint)bone < (uint)boneCount ) influences[used++] = (bone, weight);
			}
		}
		var top = influences[..used];
		top.Sort( ( a, b ) => b.Weight.CompareTo( a.Weight ) );
		if ( top.Length > 4 ) top = top[..4];
		float total = 0;
		foreach ( var x in top ) total += x.Weight;

		Span<int> bytes = stackalloc int[4];
		int sum = 0;
		for ( int i = 0; i < top.Length; i++ )
		{
			bytes[i] = (int)MathF.Round( top[i].Weight / total * 255 );
			sum += bytes[i];
		}
		if ( top.Length == 0 ) bytes[0] = sum = 255;
		bytes[0] += 255 - sum;

		for ( int i = 0; i < 4; i++ )
		{
			int bone = i < top.Length ? top[i].Bone : 0;
			if ( wide ) MemoryMarshal.Write( at[( indexOffset + i * 2 )..], (ushort)bone );
			else at[indexOffset + i] = (byte)bone;
			at[weightOffset + i] = (byte)Math.Clamp( bytes[i], 0, 255 );
		}
	}

	static void Write<T>( Span<byte> at, T value ) where T : unmanaged => MemoryMarshal.Write( at, in value );
}

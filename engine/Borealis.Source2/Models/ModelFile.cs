using System.IO;
using System.Linq;
using System.Numerics;

namespace Borealis.Source2.Models;

/// <summary>
/// A compiled model (<c>.vmdl_c</c>) with its meshes, draw calls, LODs, mesh and material groups, bounds and skeleton.
/// Mesh data can be embedded or stored in external <c>.vmesh_c</c> files.
/// </summary>
public sealed partial class ModelFile
{
	// f&rtbox: partial for the constructor of a model made from meshes (ModelFile.FromMeshes.cs). Without the reader of a compiled
	// .vmdl_c and its .vmesh_c files (Read, ReadWithMeshBuffers, Load, ModelSkeleton.Read).
	/// <summary>The model's path, <c>models/dev/box.vmdl</c>.</summary>
	public string Name { get; init; }

	/// <summary>Flags from compiling (<c>ModelFlags_t</c>): translucency, skinned meshes, no shadows...</summary>
	public ModelFlags Flags { get; init; }

	/// <summary>Its meshes (<c>m_refMeshes</c>), which draws and masks index.</summary>
	public IReadOnlyList<ModelMesh> Meshes { get; init; }

	/// <summary>
	/// Each LOD's switch distance (<c>m_lodGroupSwitchDistances</c>), compared against 50 over the screen width of a
	/// radius 0.5 sphere (<c>CModel::LODLevelForScreenSize</c>); empty for a model without LODs.
	/// </summary>
	public IReadOnlyList<float> LodSwitchDistances { get; init; }

	/// <summary>
	/// How many LODs it draws: one past the highest LOD bit any mesh uses, or one when every mesh draws at every LOD
	/// (<c>CModel::ComputeMaxLODLevelUsedByModel</c>).
	/// </summary>
	public int LodCount { get; init; }

	/// <summary>Mesh group names, by mask bit (<c>Head_@0</c> is choice 0 of body group <c>Head</c>).</summary>
	public IReadOnlyList<string> MeshGroups { get; init; }

	/// <summary>The mesh groups drawn unless something chooses others.</summary>
	public ulong DefaultMeshGroupMask { get; init; }

	/// <summary>Body groups made from the mesh groups, as <c>CModel_Imp::SetupMeshGroups</c> makes them.</summary>
	public IReadOnlyList<BodyGroup> BodyGroups { get; init; }

	/// <summary>
	/// Material groups (skins): group 0 lists the materials the others replace, entry by entry. Empty when there's only
	/// the default.
	/// </summary>
	public IReadOnlyList<MaterialGroup> MaterialGroups { get; init; }

	/// <summary>The model's skeleton: bones, parents and bind pose.</summary>
	public ModelSkeleton Skeleton { get; init; }

	/// <summary>Bounds of every mesh (<c>CModel::GetMeshBounds</c>, what <c>Model.Bounds</c> returns).</summary>
	public Vector3 Mins { get; init; }

	/// <summary>Bounds of every mesh.</summary>
	public Vector3 Maxs { get; init; }

	/// <summary>The model's key values as KV3 text (<c>m_keyValueText</c>), or empty.</summary>
	public string KeyValues { get; init; }

	/// <summary>Whether any mesh is skinned.</summary>
	public bool IsSkinned => Meshes.Any( x => x.IsSkinned );

	/// <summary>Whether any mesh has morph targets.</summary>
	public bool HasMorphs => Meshes.Any( x => x.HasMorphs );

	/// <summary>Whether it has animation of its own embedded (which isn't read).</summary>
	public bool HasAnimation { get; init; }

	/// <summary>Whether it has physics embedded (which isn't read).</summary>
	public bool HasPhysics { get; init; }

	readonly short[] remapping;
	readonly ushort[] remappingStarts;

	ModelFile( short[] remapping, ushort[] remappingStarts )
	{
		this.remapping = remapping;
		this.remappingStarts = remappingStarts;
	}

	/// <summary>A model of just these meshes, nothing else read: a test's fixture, made in code.</summary>
	internal static ModelFile OfMeshes( IReadOnlyList<ModelMesh> meshes ) => new( [], [] ) { Name = "fixture", Meshes = meshes, MeshGroups = [], BodyGroups = [], MaterialGroups = [], LodSwitchDistances = [] };

	/// <summary>The same model with other meshes (as many, in the same order): a copy with its meshes cooked (<see cref="MeshletCooker.Cook"/>).</summary>
	internal ModelFile WithMeshes( IReadOnlyList<ModelMesh> meshes ) => Copy( Name, meshes, HasAnimation );

	ModelFile Copy( string name, IReadOnlyList<ModelMesh> meshes, bool hasAnimation ) => new( remapping, remappingStarts )
	{
		Name = name,
		Flags = Flags,
		Meshes = meshes,
		LodSwitchDistances = LodSwitchDistances,
		LodCount = LodCount,
		MeshGroups = MeshGroups,
		DefaultMeshGroupMask = DefaultMeshGroupMask,
		BodyGroups = BodyGroups,
		MaterialGroups = MaterialGroups,
		Skeleton = Skeleton,
		Mins = Mins,
		Maxs = Maxs,
		KeyValues = KeyValues,
		HasAnimation = hasAnimation,
		HasPhysics = HasPhysics,
	};

	/// <summary>
	/// Let go of the CPU copy of every buffer that can be read again from where it came from (a model read with <c>again</c>,
	/// see <see cref="Read(byte[], Func{string, byte[]}, Func{byte[]})"/>), once they're on the GPU, and of its cooked levels'
	/// indices. What reads one later (meshlet and level builds, traces, readbacks) decodes it again, and it's freed by the next
	/// collection.
	/// </summary>
	public void ReleaseBuffers()
	{
		foreach ( var mesh in Meshes )
		{
			foreach ( var buffer in mesh.VertexBuffers ) buffer.Release();
			foreach ( var buffer in mesh.IndexBuffers )
			{
				buffer.Release();
				buffer.Meshlets?.Release();
			}
		}
	}

	/// <summary>
	/// The model bone each of a mesh's bones is (<c>m_remappingTable</c> from <c>m_remappingTableStarts[mesh]</c>);
	/// empty for a mesh without bones.
	/// </summary>
	public int[] MeshBoneToModelBone( int mesh )
	{
		var bones = Meshes[mesh].Bones.Count;
		if ( bones == 0 ) return [];
		if ( mesh >= remappingStarts.Length ) throw new InvalidDataException( $"{Name} has no bone remapping for mesh {mesh}" );

		var start = remappingStarts[mesh];
		var result = new int[bones];
		for ( int i = 0; i < bones; i++ ) result[i] = start + i < remapping.Length ? remapping[start + i] : -1;
		return result;
	}

	int[] aggregateDraws;

	/// <summary>
	/// Map a world aggregate fragment's stored draw descriptor index to a draw call numbered across meshes, or -1 if out of range.
	/// Use <see cref="MeshDrawCall.MeshId"/> when the IDs form a permutation, otherwise use file order.
	/// </summary>
	public int AggregateDrawCall( int drawIndex )
	{
		var draws = aggregateDraws ??= AggregateDraws( Meshes );
		return (uint)drawIndex < (uint)draws.Length ? draws[drawIndex] : -1;
	}

	/// <summary>For each draw index, the draw call with that mesh id; file order where the ids don't number the draws.</summary>
	internal static int[] AggregateDraws( IReadOnlyList<ModelMesh> meshes )
	{
		var count = meshes.Sum( x => x.DrawCalls.Count );
		var byId = new int[count];
		Array.Fill( byId, -1 );

		var call = 0;
		var numbered = true;
		foreach ( var mesh in meshes )
		{
			foreach ( var draw in mesh.DrawCalls )
			{
				if ( (uint)draw.MeshId >= (uint)count || byId[draw.MeshId] >= 0 ) numbered = false;
				else byId[draw.MeshId] = call;
				call++;
			}
		}

		if ( numbered ) return byId;
		for ( int i = 0; i < count; i++ ) byId[i] = i;
		return byId;
	}

	/// <summary>Whether mesh <paramref name="mesh"/> draws at LOD <paramref name="lod"/>.</summary>
	public bool DrawsAtLod( int mesh, int lod ) => (Meshes[mesh].LodMask & (1 << lod)) != 0;

	/// <summary>The LOD <c>CModel::LODLevelForScreenSize</c> picks for a sphere of radius 0.5 this many pixels wide.</summary>
	public int LodForScreenSize( float screenWidthInPixels, float scale = 1 )
	{
		var metric = screenWidthInPixels > 0 ? 50.0f / screenWidthInPixels : 0;
		var lod = Math.Max( LodSwitchDistances.Count - 1, 0 );
		for ( ; lod > 0; lod-- )
		{
			var distance = LodSwitchDistances[lod] * scale;
			if ( distance > 0 && distance < metric ) break;
		}

		return lod;
	}

	/// <summary>
	/// The material a draw uses with material group <paramref name="group"/>: its own, or the group's entry where group
	/// 0 lists it (<c>CModel::GetMaterialReplacementForGroup</c>).
	/// </summary>
	public string MaterialFor( string material, int group )
	{
		if ( group <= 0 || group >= MaterialGroups.Count ) return material;
		var defaults = MaterialGroups[0].Materials;
		for ( int i = 0; i < defaults.Count && i < MaterialGroups[group].Materials.Count; i++ )
		{
			if ( string.Equals( defaults[i], material, StringComparison.OrdinalIgnoreCase ) ) return MaterialGroups[group].Materials[i];
		}

		return material;
	}

	/// <summary>
	/// Each group table entry owns one visibility bit, even if several entries draw the same mesh.
	/// </summary>
	internal static BodyGroup[] MakeBodyGroups( IReadOnlyList<string> meshGroups, ModelMesh[] meshes )
	{
		if ( meshGroups.Count == 0 )
			return meshes.Length == 0 ? [] : [new BodyGroup( "Body", [meshes[0].MeshGroupMask] )];

		var groups = new Dictionary<string, List<(string Name, ulong Mask)>>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < meshGroups.Count; i++ )
		{
			var entry = meshGroups[i];
			var label = entry.IndexOf( "_#&", StringComparison.Ordinal );
			var group = label < 0 ? entry : entry[..label];
			var choice = label < 0 ? null : entry[(label + 3)..];
			var index = group.LastIndexOf( "_@", StringComparison.Ordinal );
			// Retail destruction models with more than 64 names repeat the same 64 mask bits.
			ulong bit = 1UL << (i % 64);
			if ( index < 0 )
			{
				// Older games store independently selectable mesh groups without a choice index.
				groups[group] = [("Off", 0), (choice ?? group, bit)];
				continue;
			}

			var part = group[..index];
			if ( !groups.TryGetValue( part, out var choices ) )
				groups.Add( part, choices = [] );
			choice ??= meshes.FirstOrDefault( m => (m.MeshGroupMask & bit) != 0 )?.Name ?? "empty";
			choices.Add( (choice, bit) );
		}

		return groups.Select( g => new BodyGroup( g.Key, g.Value.Select( c => c.Mask ).ToArray() )
		{
			ChoiceNames = g.Value.Select( c => c.Name ).ToArray()
		} ).ToArray();
	}

	/// <inheritdoc/>
	public override string ToString() => Name;
}

/// <summary>A body group: its name and each choice's mesh group mask.</summary>
public sealed record BodyGroup( string Name, IReadOnlyList<ulong> Choices )
{
	/// <summary>Choice labels in the same order as their visibility masks.</summary>
	internal IReadOnlyList<string> ChoiceNames { get; init; } = [];

	/// <summary>Every mesh group any choice draws.</summary>
	public ulong Mask => Choices.Aggregate( 0ul, ( a, b ) => a | b );
}

/// <summary>A material group (skin): its name and materials, entry by entry against group 0's.</summary>
public sealed record MaterialGroup( string Name, IReadOnlyList<string> Materials );

/// <summary>
/// The model's skeleton (<c>ModelSkeletonData_t</c>): bone names, parents (-1 for roots), flags, bounding sphere radii
/// and the bind pose in parent space.
/// </summary>
public sealed class ModelSkeleton
{
	/// <summary>Bone names.</summary>
	public IReadOnlyList<string> Names { get; init; } = [];

	/// <summary>Each bone's parent, -1 for a root.</summary>
	public IReadOnlyList<int> Parents { get; init; } = [];

	/// <summary>Each bone's flags (<c>CModelSkeleton::BoneFlags_t</c>).</summary>
	public IReadOnlyList<uint> Flags { get; init; } = [];

	/// <summary>Each bone's bounding sphere radius.</summary>
	public IReadOnlyList<float> Spheres { get; init; } = [];

	/// <summary>Each bone's bind pose position, relative to its parent.</summary>
	public IReadOnlyList<Vector3> Positions { get; init; } = [];

	/// <summary>Each bone's bind pose rotation, relative to its parent.</summary>
	public IReadOnlyList<Quaternion> Rotations { get; init; } = [];

	/// <summary>How many bones.</summary>
	public int Count => Names.Count;

	/// <summary>A bone's index by name, or -1.</summary>
	public int IndexOf( string name )
	{
		for ( int i = 0; i < Names.Count; i++ )
		{
			if ( string.Equals( Names[i], name, StringComparison.OrdinalIgnoreCase ) ) return i;
		}

		return -1;
	}

	/// <summary>
	/// Every bone's bind pose in the model's space (parents come before children), as <c>System.Numerics</c> matrices
	/// (row vectors: a point is transformed by <c>Vector3.Transform( p, m )</c>).
	/// </summary>
	public Matrix4x4[] BindPose()
	{
		var result = new Matrix4x4[Count];
		for ( int i = 0; i < result.Length; i++ )
		{
			var local = Matrix4x4.CreateFromQuaternion( Rotations[i] ) * Matrix4x4.CreateTranslation( Positions[i] );
			var parent = Parents[i];
			result[i] = parent >= 0 && parent < i ? local * result[parent] : local;
		}

		return result;
	}
}

/// <summary><c>ModelFlags_t</c>.</summary>
[Flags]
public enum ModelFlags : uint
{
#pragma warning disable CS1591
	None = 0,
	Translucent = 1 << 0,
	TranslucentTwoPass = 1 << 1,
	RuntimeCombined = 1 << 2,
	Source1Import = 1 << 3,
	PartChild = 1 << 4,
	HasSkinnedMeshes = 1 << 10,
	NoForcedFade = 1 << 11,
	ForcePhonemeCrossfade = 1 << 12,
	DoNotCastShadows = 1 << 17,
	NoAnimEvents = 1 << 20,
	AnimationDrivenFlexes = 1 << 21,
	ImplicitBindPoseSequence = 1 << 22,
	ModelDoc = 1 << 23,
#pragma warning restore CS1591
}

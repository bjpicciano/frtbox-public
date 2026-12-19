using Borealis.Vulkan;
using Borealis.Source2.Compression;
using Borealis.Shaders;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;

namespace Borealis.Source2.Models;

/// <summary>
/// One of a model's meshes (<c>CRenderMesh</c>): its vertex and index buffers, decoded, and its draw calls, bounds and
/// skeleton. Embedded in a <c>.vmdl_c</c> as an <c>MDAT</c> (KV3) and <c>MBUF</c> (buffers) block pair, or a
/// <c>.vmesh_c</c> of its own (<c>DATA</c> and <c>VBIB</c>).
/// </summary>
public sealed class ModelMesh
{
	// f&rtbox: without the reader of a compiled .vmesh_c (Read, ReadBuffers, Reload, MeshDrawCall.Read) and what repaired the draws
	// it read.
	/// <summary>Its name: <c>body_lod0</c>, the model's file name for single-mesh models.</summary>
	public string Name { get; init; }

	/// <summary>Its index among the model's meshes, what draws name it by.</summary>
	public int Index { get; init; }

	/// <summary>The mesh groups (bits) it belongs to: a body group choice, or all of them.</summary>
	public ulong MeshGroupMask { get; init; }

	/// <summary>The LODs (bits) it draws at; 0xFF for every LOD.</summary>
	public byte LodMask { get; init; }

	/// <summary>Bounds of its draws in the model's space (the union of its scene objects').</summary>
	public Vector3 Mins { get; init; }

	/// <summary>Bounds of its draws in the model's space.</summary>
	public Vector3 Maxs { get; init; }

	/// <summary>Its vertex buffers, decoded.</summary>
	public IReadOnlyList<MeshVertexBuffer> VertexBuffers { get; init; }

	/// <summary>Its index buffers, decoded.</summary>
	public IReadOnlyList<MeshIndexBuffer> IndexBuffers { get; init; }

	/// <summary>Its draw calls, across its scene objects in order (as <c>IModel::GetDrawCallInfo</c> numbers them).</summary>
	public IReadOnlyList<MeshDrawCall> DrawCalls { get; init; }

	/// <summary>The bones its vertices are weighted to, in its own order; empty when it isn't skinned.</summary>
	public IReadOnlyList<MeshBone> Bones { get; init; }

	/// <summary>Bone weights per vertex its skinning uses (<c>m_nBoneWeightCount</c>).</summary>
	public int BoneWeightCount { get; init; }

	/// <summary>Whether it has morph targets (an <c>MRPH</c> block).</summary>
	public bool HasMorphs { get; init; }

	/// <summary>Its morph targets and flex rules, or null when it has none (or they couldn't be read).</summary>
	public MorphSet Morphs { get; init; }

	/// <summary>The compiled morph texture its morphs are baked into, or null.</summary>
	public string MorphTexture { get; init; }

	/// <summary>Whether it's skinned: it has bones.</summary>
	public bool IsSkinned => Bones.Count > 0;

	/// <summary>
	/// Vertices its draws use, as <c>CRenderMesh::CalculateNumTriangles</c> counts them: each draw's count, once per
	/// vertex buffer per scene object.
	/// </summary>
	public int VertexCount
	{
		get
		{
			var count = 0;
			var counted = new HashSet<(int, int)>();
			foreach ( var draw in DrawCalls )
			{
				var added = false;
				foreach ( var (buffer, _) in draw.VertexBuffers ) added |= counted.Add( (draw.SceneObject, buffer) );
				if ( added ) count += draw.VertexCount;
			}

			return count;
		}
	}

	/// <summary>Triangles its draws draw.</summary>
	public int TriangleCount => DrawCalls.Sum( x => x.IndexCount / 3 );

	/// <inheritdoc/>
	public override string ToString() => Name;

	/// <summary>The same mesh over other buffers (as many, laid out the same): a cooked copy's.</summary>
	internal ModelMesh WithBuffers( IReadOnlyList<MeshVertexBuffer> vertexBuffers, IReadOnlyList<MeshIndexBuffer> indexBuffers ) => new()
	{
		Name = Name,
		Index = Index,
		MeshGroupMask = MeshGroupMask,
		LodMask = LodMask,
		Mins = Mins,
		Maxs = Maxs,
		VertexBuffers = vertexBuffers,
		IndexBuffers = indexBuffers,
		DrawCalls = DrawCalls,
		Bones = Bones,
		BoneWeightCount = BoneWeightCount,
		HasMorphs = HasMorphs,
		Morphs = Morphs,
		MorphTexture = MorphTexture,
	};
}

/// <summary>
/// A decoded vertex buffer: <paramref name="Count"/> vertices of <paramref name="Stride"/> bytes laid out as
/// <paramref name="Fields"/> say.
/// </summary>
public sealed record MeshVertexBuffer( int Count, int Stride, VertexField[] Fields, byte[] Data )
{
	// Apart from the record, so its equality (the bytes by reference) doesn't change when they're let go
	readonly BufferBytes data = new( Data );

	/// <summary>
	/// The vertices' bytes. A buffer read from a file whose bytes were let go (<see cref="Release"/>) decodes them again,
	/// and keeps them only weakly after.
	/// </summary>
	public byte[] Data { get => data.Get(); init => data = new( value ); }

	/// <summary>Decodes the bytes again, for a buffer that can be let go of.</summary>
	internal Func<byte[]> Again { init => data.Again = value; }

	/// <summary>Let go of the bytes once they're on the GPU, when <see cref="Again"/> can get them back: nothing holds them until the next read.</summary>
	internal void Release() => data.Release();

	/// <summary>The field with a semantic (case doesn't matter, as native matches them) and index, or null.</summary>
	public VertexField? Find( string semantic, int index = 0 )
	{
		foreach ( var field in Fields )
		{
			if ( field.SemanticIndex == index && string.Equals( field.Semantic, semantic, StringComparison.OrdinalIgnoreCase ) ) return field;
		}

		return null;
	}

	/// <summary>
	/// Whether normals and tangents are packed in the 32-bit normal field (<c>DeriveVertexBufferLayoutFromFields</c>):
	/// octahedral normal and diamond tangent in 10:10:10:2, or the older 8:8:8:8 encoding.
	/// </summary>
	public bool CompressedTangentFrame => Find( "NORMAL" )?.PacksTangentFrame == true;

	/// <summary>
	/// Whether the normal field holds the older 8:8:8:8 encoding (<c>PackNormal_UBYTE4</c>), which native repacks once it
	/// knows the material's shader can decode the 10:10:10:2 one (<see cref="TangentFrame.RepackLegacy"/>).
	/// </summary>
	public bool LegacyTangentFrame => Find( "NORMAL" )?.Format is ColorFormat.R8G8B8A8_UNORM;

	/// <summary>A float field's values for a vertex (position, normal, uv...), widened to four.</summary>
	public Vector4 Read( VertexField field, int vertex ) => field.Read( Data.AsSpan( vertex * Stride + field.Offset ) );

	/// <inheritdoc/>
	public override string ToString() => $"{Count} x {Stride} ({string.Join( ", ", Fields )})";
}

/// <summary>A decoded index buffer: <paramref name="Count"/> indices of <paramref name="Size"/> bytes (2 or 4).</summary>
public sealed record MeshIndexBuffer( int Count, int Size, byte[] Data )
{
	// Apart from the record, so its equality (the bytes by reference) doesn't change when they're let go
	readonly BufferBytes data = new( Data );

	/// <summary>
	/// The indices' bytes. A buffer read from a file whose bytes were let go (<see cref="Release"/>) decodes them again,
	/// and keeps them only weakly after.
	/// </summary>
	public byte[] Data { get => data.Get(); init => data = new( value ); }

	/// <summary>Decodes the bytes again, for a buffer that can be let go of.</summary>
	internal Func<byte[]> Again { init => data.Again = value; }

	/// <summary>Let go of the bytes once they're on the GPU, when <see cref="Again"/> can get them back: nothing holds them until the next read.</summary>
	internal void Release() => data.Release();

	/// <summary>Made by the reader, not in the file: the counting indices of a mesh's unindexed draws.</summary>
	public bool Generated { get; init; }

	/// <summary>The meshlets the resource compiler cooked for ranges of it (their indices in meshlet order), or null.</summary>
	public CookedMeshlets Meshlets { get; init; }

	// 32-bit indices held as they are, for a buffer made of them (Wide) rather than of bytes
	readonly uint[] wide;

	MeshIndexBuffer( uint[] indices ) : this( indices.Length, 4, null ) => wide = indices;

	/// <summary>
	/// A buffer of 32-bit indices read through <see cref="this[int]"/> from the array itself, not copied into bytes (a
	/// generated LOD level's, for its meshlets): <see cref="Data"/> is null.
	/// </summary>
	public static MeshIndexBuffer Wide( uint[] indices ) => new( indices );

	/// <summary>An index.</summary>
	public uint this[int i] => wide is not null ? wide[i] : Size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian( Data.AsSpan( i * 2 ) ) : BinaryPrimitives.ReadUInt32LittleEndian( Data.AsSpan( i * 4 ) );

	/// <inheritdoc/>
	public override string ToString() => $"{Count} x {Size}";
}

/// <summary>
/// The bytes of a decoded buffer. Ones read from a file can be let go once they're on the GPU (<see cref="Release"/>): the
/// next read decodes them again (<see cref="Again"/>) and they're kept weakly after, so the reads of a build in a row decode
/// once, and nothing holds them between builds.
/// </summary>
internal sealed class BufferBytes
{
	byte[] strong;
	WeakReference<byte[]> weak;

	/// <summary>Decodes the bytes again; null for bytes that can't be got back, which are never let go.</summary>
	public Func<byte[]> Again;

	public BufferBytes( byte[] bytes ) => strong = bytes;

	public byte[] Get() => Volatile.Read( ref strong ) ?? (Again is null ? null : Decode());

	byte[] Decode()
	{
		if ( weak is { } cached && cached.TryGetTarget( out var alive ) ) return alive;
		lock ( this )
		{
			if ( strong is { } resident ) return resident;
			if ( weak is { } kept && kept.TryGetTarget( out var again ) ) return again;
			var bytes = Again();
			if ( weak is null ) weak = new( bytes );
			else weak.SetTarget( bytes );
			return bytes;
		}
	}

	public void Release()
	{
		if ( Again is null ) return;
		lock ( this )
		{
			if ( strong is not { } bytes ) return;
			if ( weak is null ) weak = new( bytes );
			else weak.SetTarget( bytes );
			Volatile.Write( ref strong, null );
		}
	}
}

/// <summary>
/// A vertex buffer field (<c>RenderMeshInputLayoutField_t</c>): its semantic name and index, format, offset, slot and
/// whether it steps per instance.
/// </summary>
public readonly record struct VertexField( string Semantic, int SemanticIndex, ColorFormat Format, int Offset, int Slot, bool PerInstance, int InstanceStepRate )
{
	internal bool PacksTangentFrame => Format is ColorFormat.R10G10B10A2_UNORM or ColorFormat.R8G8B8A8_UNORM or ColorFormat.R32_UINT;

	// The semantics compiled meshes use, shared by every field naming one rather than a string per field read
	static readonly string[] KnownSemantics = ["POSITION", "NORMAL", "TEXCOORD", "TANGENT", "COLOR", "BLENDINDICES", "BLENDWEIGHT", "BLENDWEIGHTS", "BINORMAL", "PSIZE", "POSITIONT"];

	/// <summary>A semantic's name from its ASCII bytes: the shared string for a known one (exactly as spelled), a new one otherwise.</summary>
	internal static string SemanticName( ReadOnlySpan<byte> ascii )
	{
		foreach ( var known in KnownSemantics )
		{
			if ( System.Text.Ascii.Equals( ascii, known ) ) return known;
		}

		return Encoding.ASCII.GetString( ascii );
	}

	/// <summary>A semantic's name: the shared string for a known one (exactly as spelled), else the one given.</summary>
	internal static string SemanticName( string name )
	{
		foreach ( var known in KnownSemantics )
		{
			if ( string.Equals( name, known, StringComparison.Ordinal ) ) return known;
		}

		return name;
	}
	internal bool NeedsTangentRepack => Semantic.Equals( "NORMAL", StringComparison.OrdinalIgnoreCase )
		&& Format is ColorFormat.R8G8B8A8_UNORM or ColorFormat.R32_UINT;

	/// <summary>
	/// The semantic as a vertex shader's attribute map names it (<c>SemanticUsageVulkan_t</c>), or null when it's
	/// one no shader reads.
	/// </summary>
	public VertexSemantic? Usage => Semantic.ToUpperInvariant() switch
	{
		"POSITION" => VertexSemantic.Position,
		"BLENDWEIGHT" or "BLENDWEIGHTS" => VertexSemantic.BlendWeight,
		"BLENDINDICES" => VertexSemantic.BlendIndices,
		"NORMAL" => VertexSemantic.Normal,
		"PSIZE" => VertexSemantic.PointSize,
		"TEXCOORD" => VertexSemantic.TexCoord,
		"TANGENT" => VertexSemantic.Tangent,
		"BINORMAL" => VertexSemantic.Binormal,
		"POSITIONT" => VertexSemantic.PositionT,
		"COLOR" => VertexSemantic.Color,
		_ => null,
	};

	/// <summary>The Borealis.Vulkan vertex format it's read as, or null for a format there isn't one for.</summary>
	public VertexFormat? VertexFormat => Format switch
	{
		ColorFormat.R32_FLOAT => Vulkan.VertexFormat.Float,
		ColorFormat.R32G32_FLOAT => Vulkan.VertexFormat.Float2,
		ColorFormat.R32G32B32_FLOAT => Vulkan.VertexFormat.Float3,
		ColorFormat.R32G32B32A32_FLOAT => Vulkan.VertexFormat.Float4,
		ColorFormat.R16G16_FLOAT => Vulkan.VertexFormat.Half2,
		ColorFormat.R16G16B16A16_FLOAT => Vulkan.VertexFormat.Half4,
		ColorFormat.R8G8B8A8_UNORM => Vulkan.VertexFormat.UByte4Norm,
		ColorFormat.R8G8B8A8_SNORM => Vulkan.VertexFormat.Byte4Norm,
		ColorFormat.R8G8B8A8_UINT => Vulkan.VertexFormat.UByte4,
		ColorFormat.R10G10B10A2_UNORM => Vulkan.VertexFormat.UInt1010102Norm,
		ColorFormat.R16G16_SNORM => Vulkan.VertexFormat.Short2Norm,
		ColorFormat.R16G16_UNORM => Vulkan.VertexFormat.UShort2Norm,
		ColorFormat.R32_UINT => Vulkan.VertexFormat.UInt,
		ColorFormat.R32G32_UINT => Vulkan.VertexFormat.UInt2,
		ColorFormat.R32G32B32_UINT => Vulkan.VertexFormat.UInt3,
		ColorFormat.R32G32B32A32_UINT => Vulkan.VertexFormat.UInt4,
		_ => null,
	};

	/// <summary>Read a float-valued field (float, half or unorm formats) from a vertex's bytes, widened to four.</summary>
	public Vector4 Read( ReadOnlySpan<byte> at )
	{
		return Format switch
		{
			ColorFormat.R32_FLOAT => new Vector4( F( at, 0 ), 0, 0, 0 ),
			ColorFormat.R32G32_FLOAT => new Vector4( F( at, 0 ), F( at, 1 ), 0, 0 ),
			ColorFormat.R32G32B32_FLOAT => new Vector4( F( at, 0 ), F( at, 1 ), F( at, 2 ), 0 ),
			ColorFormat.R32G32B32A32_FLOAT => new Vector4( F( at, 0 ), F( at, 1 ), F( at, 2 ), F( at, 3 ) ),
			ColorFormat.R16G16_UINT => new Vector4( BinaryPrimitives.ReadUInt16LittleEndian( at ), BinaryPrimitives.ReadUInt16LittleEndian( at[2..] ), 0, 0 ),
			ColorFormat.R16G16_SINT => new Vector4( BinaryPrimitives.ReadInt16LittleEndian( at ), BinaryPrimitives.ReadInt16LittleEndian( at[2..] ), 0, 0 ),
			ColorFormat.R32G32_UINT => new Vector4( BinaryPrimitives.ReadUInt32LittleEndian( at ), BinaryPrimitives.ReadUInt32LittleEndian( at[4..] ), 0, 0 ),
			ColorFormat.R32G32_SINT => new Vector4( BinaryPrimitives.ReadInt32LittleEndian( at ), BinaryPrimitives.ReadInt32LittleEndian( at[4..] ), 0, 0 ),
			ColorFormat.R16G16_UNORM => new Vector4( BinaryPrimitives.ReadUInt16LittleEndian( at ) / 65535f, BinaryPrimitives.ReadUInt16LittleEndian( at[2..] ) / 65535f, 0, 0 ),
			ColorFormat.R16G16_SNORM => new Vector4( Math.Max( -1, BinaryPrimitives.ReadInt16LittleEndian( at ) / 32767f ), Math.Max( -1, BinaryPrimitives.ReadInt16LittleEndian( at[2..] ) / 32767f ), 0, 0 ),
			ColorFormat.R16G16_FLOAT => new Vector4( H( at, 0 ), H( at, 1 ), 0, 0 ),
			ColorFormat.R16G16B16A16_FLOAT => new Vector4( H( at, 0 ), H( at, 1 ), H( at, 2 ), H( at, 3 ) ),
			ColorFormat.R8G8B8A8_UNORM => new Vector4( at[0], at[1], at[2], at[3] ) / 255f,
			ColorFormat.R8G8B8A8_SNORM => new Vector4( Snorm8( at[0] ), Snorm8( at[1] ), Snorm8( at[2] ), Snorm8( at[3] ) ),
			ColorFormat.R8G8B8A8_UINT => new Vector4( at[0], at[1], at[2], at[3] ),
			_ => throw new NotSupportedException( $"Reading {Format} on the CPU" ),
		};
	}

	static float Snorm8( byte value ) => Math.Max( -1f, unchecked((sbyte)value) / 127f );
	static float F( ReadOnlySpan<byte> at, int i ) => BinaryPrimitives.ReadSingleLittleEndian( at[(i * 4)..] );
	static float H( ReadOnlySpan<byte> at, int i ) => (float)BinaryPrimitives.ReadHalfLittleEndian( at[(i * 2)..] );

	/// <inheritdoc/>
	public override string ToString() => $"{Semantic}{SemanticIndex} {Format} @{Offset}";
}

/// <summary>
/// A draw call (<c>CMaterialDrawDescriptor</c>): a range of one index buffer drawn with a material over one or more
/// vertex buffers.
/// </summary>
public sealed record MeshDrawCall
{
	/// <summary>The scene object (<c>CSceneObjectData</c>) of its mesh it's in; almost always 0.</summary>
	public int SceneObject { get; init; }

	/// <summary>The primitive (<c>RenderPrimitiveType_t</c>): triangles for every compiled model.</summary>
	public PrimitiveKind Primitive { get; init; }

	/// <summary>Added to every index.</summary>
	public int BaseVertex { get; init; }

	/// <summary>Vertices the draw's indices reach.</summary>
	public int VertexCount { get; init; }

	/// <summary>The first index.</summary>
	public int StartIndex { get; init; }

	/// <summary>Indices drawn.</summary>
	public int IndexCount { get; init; }

	/// <summary>Instances (0: not instanced).</summary>
	public int InstanceCount { get; init; }

	/// <summary>Texels per unit, for texture streaming.</summary>
	public float UvDensity { get; init; }

	/// <summary>A linear colour multiplied in for static objects (<c>m_vTintColor</c>), (1, 1, 1) for none.</summary>
	public Vector3 Tint { get; init; }

	/// <summary>The material, <c>materials/dev/primary_white.vmat</c>.</summary>
	public string Material { get; init; }

	/// <summary>The mesh's vertex buffers the draw binds, by index, and the byte offset each is bound at.</summary>
	public IReadOnlyList<(int Buffer, int Offset)> VertexBuffers { get; init; }

	/// <summary>The mesh's index buffer the draw reads, and the byte offset it's bound at.</summary>
	public (int Buffer, int Offset) IndexBuffer { get; init; }

	/// <summary>Flags compiled into the draw (<c>RenderMeshDrawPrimitiveFlags_t</c>, from its <c>m_b*</c> keys).</summary>
	public MeshDrawFlags Flags { get; init; }

	/// <summary>
	/// Whether its bound normal field packs normals and tangents together, which is what native sets
	/// <c>UncompressedTangentFrame</c> from at load (<c>CRenderMesh::CreateBufferResources</c>), whatever the flag says.
	/// </summary>
	public bool CompressedTangentFrame { get; init; }

	/// <summary>Per-draw culling data's index (<c>m_CullDataIndex</c>), -1 for none.</summary>
	public int CullDataIndex { get; init; }

	/// <summary>
	/// The id the mesh compiler kept from the mesh the draw was made from (<c>m_nMeshID</c>), -1 where none is written. A
	/// world aggregate's fragment names its draw by this id (<see cref="ModelFile.AggregateDrawCall"/>).
	/// </summary>
	public int MeshId { get; init; } = -1;

	/// <inheritdoc/>
	public override string ToString() => $"{Material} [{StartIndex}, +{IndexCount}]";
}

/// <summary>A mesh bone: its name, its parent's name and its inverse bind pose in the model's space.</summary>
public readonly record struct MeshBone( string Name, string Parent, Matrix4x4 InverseBindPose );

/// <summary><c>RenderPrimitiveType_t</c>.</summary>
public enum PrimitiveKind
{
#pragma warning disable CS1591
	Points,
	Lines,
	LinesWithAdjacency,
	LineStrip,
	LineStripWithAdjacency,
	Triangles,
	TrianglesWithAdjacency,
	TriangleStrip,
	TriangleStripWithAdjacency,
	Instanced,
	Unknown = 255,
#pragma warning restore CS1591
}

/// <summary><c>RenderMeshDrawPrimitiveFlags_t</c>.</summary>
[Flags]
public enum MeshDrawFlags
{
#pragma warning disable CS1591
	None = 0,
	ShadowFastPath = 0x1,
	CompressedNormalTangent = 0x2,
	NotMatchedToMaterial = 0x8,
	BakedLightingFromVertexStream = 0x10,
	BakedLightingFromLightmap = 0x20,
	CanBatchWithDynamicShaderConstants = 0x40,
	DrawLast = 0x80,
	HasCullingData = 0x1000,
#pragma warning restore CS1591
}

/// <summary>The vertex field formats compiled meshes use (<c>ColorFormat_t</c>, DXGI's numbering).</summary>
public enum ColorFormat : uint
{
#pragma warning disable CS1591
	Unknown = 0,
	R32G32B32A32_FLOAT = 2,
	R32G32B32A32_UINT = 3,
	R32G32B32A32_SINT = 4,
	R32G32B32_FLOAT = 6,
	R32G32B32_UINT = 7,
	R32G32B32_SINT = 8,
	R16G16B16A16_FLOAT = 10,
	R16G16B16A16_UNORM = 11,
	R16G16B16A16_UINT = 12,
	R16G16B16A16_SNORM = 13,
	R16G16B16A16_SINT = 14,
	R32G32_FLOAT = 16,
	R32G32_UINT = 17,
	R32G32_SINT = 18,
	R10G10B10A2_UNORM = 24,
	R10G10B10A2_UINT = 25,
	R11G11B10_FLOAT = 26,
	R8G8B8A8_UNORM = 28,
	R8G8B8A8_UINT = 30,
	R8G8B8A8_SNORM = 31,
	R8G8B8A8_SINT = 32,
	R16G16_FLOAT = 34,
	R16G16_UNORM = 35,
	R16G16_UINT = 36,
	R16G16_SNORM = 37,
	R16G16_SINT = 38,
	R32_FLOAT = 41,
	R32_UINT = 42,
	R32_SINT = 43,
#pragma warning restore CS1591
}

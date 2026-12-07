using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Borealis.Source2.Models;

/// <summary>
/// A range's meshlets as a cooker cuts them (Borealis.Backend's <c>MeshletBuilder</c>): its index values in meshlet order
/// and its 32-byte records, or null to leave the range as it is. <paramref name="position"/> takes a vertex of the buffer
/// (<paramref name="baseVertex"/> plus an index).
/// </summary>
public delegate (uint[] Indices, byte[] Records)? MeshletCut( uint[] indices, Func<int, Vector3> position, int baseVertex );

/// <summary>
/// A range's generated LOD levels as a cooker makes them (Borealis.Backend's <c>LodBuilder</c>, from the same attributes a
/// load reads): each level's index values and its error, empty when nothing simplifies; null to leave them to the load.
/// </summary>
public delegate (uint[][] Levels, float[] Errors)? LevelCut( uint[] indices, MeshVertexBuffer vertices, VertexField position, int baseVertex );

/// <summary>
/// What the resource compiler writes for a mesh's meshlets (<c>compilemeshlets.cpp</c>), done to a <c>.vmesh_c</c> already
/// compiled: for content whose source isn't at hand (a workshop map), to load it as a recompile would.
/// </summary>
public static class MeshletCooker
{
	// f&rtbox: without CookMesh, which cooked a compiled mesh's buffers as they were read.
	/// <summary>
	/// A mesh already read, cooked as <see cref="CookMesh"/> cooks its file: the same mesh with its index buffers' ranges in
	/// meshlet order and their <see cref="MeshIndexBuffer.Meshlets"/>, or null when there's nothing to cook.
	/// </summary>
	public static ModelMesh Cook( ModelMesh mesh, int maxVertices, int maxTriangles, MeshletCut cut, CookedLodConfig? lods = null, LevelCut levels = null )
	{
		if ( mesh.HasMorphs || Cut( mesh, maxVertices, maxTriangles, cut, lods, levels ) is not var (indexData, block) ) return null;
		var indexBuffers = mesh.IndexBuffers.Select( ( b, i ) => indexData[i] is { } data ? b with { Data = data } : b ).ToArray();
		var vertexBuffers = mesh.VertexBuffers.ToArray();
		var cooked = CookedMeshlets.Read( block, vertexBuffers, indexBuffers );
		for ( int i = 0; i < indexBuffers.Length; i++ )
		{
			if ( cooked?[i] is { } meshlets ) indexBuffers[i] = indexBuffers[i] with { Meshlets = meshlets };
		}

		return mesh.WithBuffers( vertexBuffers, indexBuffers );
	}

	/// <summary>
	/// Each index buffer's data with its draws' ranges in meshlet order (null for one left as it was), and the block; null
	/// when no range is cut.
	/// </summary>
	static (byte[][] IndexData, byte[] Block)? Cut( ModelMesh mesh, int maxVertices, int maxTriangles, MeshletCut cut, CookedLodConfig? lods, LevelCut levelCut )
	{
		if ( mesh.IsSkinned ) return null;

		var indexData = new byte[mesh.IndexBuffers.Count][];
		var ranges = new List<(int IndexBuffer, int VertexBuffer, int Start, int Count, int BaseVertex, int First, int Records, bool Levels, int FirstLevel, int LevelCount)>();
		var records = new MemoryStream();
		var levels = new MemoryStream();
		var levelIndices = new List<uint>();
		var levelCount = 0;
		foreach ( var draw in mesh.DrawCalls )
		{
			if ( draw.Primitive != PrimitiveKind.Triangles || draw.IndexCount < 3 || draw.IndexCount % 3 != 0 || draw.VertexBuffers.Count == 0 ) continue;
			var (vbIndex, vbOffset) = draw.VertexBuffers[0];
			var (ibIndex, ibOffset) = draw.IndexBuffer;
			if ( (uint)vbIndex >= (uint)mesh.VertexBuffers.Count || (uint)ibIndex >= (uint)mesh.IndexBuffers.Count ) continue;
			var vb = mesh.VertexBuffers[vbIndex];
			var ib = mesh.IndexBuffers[ibIndex];
			if ( ib.Generated || vb.Stride == 0 || vb.Find( "BLENDINDICES" ) is not null || vb.Find( "POSITION" ) is not { Format: ColorFormat.R32G32B32_FLOAT } position ) continue;

			var start = ibOffset / ib.Size + draw.StartIndex;
			var baseVertex = vbOffset / vb.Stride + draw.BaseVertex;
			if ( start < 0 || start + draw.IndexCount > ib.Count ) continue;

			// Each range once, and none over another: reordering one would reorder the other's triangles
			var end = start + draw.IndexCount;
			if ( ranges.Exists( r => r.IndexBuffer == ibIndex && r.Start < end && start < r.Start + r.Count ) ) continue;

			var data = indexData[ibIndex] ??= (byte[])ib.Data.Clone();
			var indices = new uint[draw.IndexCount];
			for ( int k = 0; k < indices.Length; k++ ) indices[k] = ib.Size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian( data.AsSpan( (start + k) * 2 ) ) : BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( (start + k) * 4 ) );
			Vector3 At( int v ) { var p = vb.Read( position, v ); return new Vector3( p.X, p.Y, p.Z ); }
			if ( cut( indices, At, baseVertex ) is not { } made ) continue;
			var (ordered, cutRecords) = made;
			if ( ordered.Length != indices.Length || cutRecords.Length == 0 || cutRecords.Length % CookedMeshlets.RecordBytes != 0 ) continue;

			for ( int k = 0; k < ordered.Length; k++ )
			{
				if ( ib.Size == 2 ) BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( (start + k) * 2 ), (ushort)ordered[k] );
				else BinaryPrimitives.WriteUInt32LittleEndian( data.AsSpan( (start + k) * 4 ), ordered[k] );
			}

			var first = (int)(records.Length / CookedMeshlets.RecordBytes);
			records.Write( cutRecords );

			// Its levels (from the range as compiled: they don't depend on its order), each with meshlets of its own
			var firstLevel = levelCount;
			var made2 = lods is not null && levelCut is not null ? levelCut( indices, vb, position, baseVertex ) : null;
			if ( made2 is var (levelIndexValues, errors) )
			{
				for ( int k = 0; k < levelIndexValues.Length; k++ )
				{
					var level = levelIndexValues[k];
					int levelRecords = 0, levelFirst = (int)(records.Length / CookedMeshlets.RecordBytes);
					if ( cut( level, At, baseVertex ) is var (levelOrdered, levelCutRecords) && levelOrdered.Length == level.Length && levelCutRecords.Length > 0 )
					{
						level = levelOrdered;
						records.Write( levelCutRecords );
						levelRecords = levelCutRecords.Length / CookedMeshlets.RecordBytes;
					}

					var entry = new byte[CookedMeshlets.LevelBytes].AsSpan();
					BinaryPrimitives.WriteInt32LittleEndian( entry, levelIndices.Count );
					BinaryPrimitives.WriteInt32LittleEndian( entry[4..], level.Length );
					BinaryPrimitives.WriteSingleLittleEndian( entry[8..], errors[k] );
					BinaryPrimitives.WriteInt32LittleEndian( entry[12..], levelRecords > 0 ? levelFirst : 0 );
					BinaryPrimitives.WriteInt32LittleEndian( entry[16..], levelRecords );
					levels.Write( entry );
					levelIndices.AddRange( level );
					levelCount++;
				}
			}

			ranges.Add( (ibIndex, vbIndex, start, draw.IndexCount, baseVertex, first, cutRecords.Length / CookedMeshlets.RecordBytes, made2 is not null, firstLevel, levelCount - firstLevel) );
		}

		if ( ranges.Count == 0 ) return null;

		// The block: header, ranges, records, levels, level indices
		var hasLevels = lods is not null && levelCut is not null;
		var rangesAt = CookedMeshlets.HeaderBytes;
		var recordsAt = rangesAt + ranges.Count * CookedMeshlets.RangeBytes;
		var levelsAt = recordsAt + (int)records.Length;
		var levelIndicesAt = levelsAt + (int)levels.Length;
		var block = new byte[levelIndicesAt + levelIndices.Count * 4];
		var span = block.AsSpan();
		BinaryPrimitives.WriteUInt32LittleEndian( span, CookedMeshlets.Magic );
		BinaryPrimitives.WriteUInt32LittleEndian( span[4..], CookedMeshlets.Version );
		BinaryPrimitives.WriteUInt16LittleEndian( span[8..], (ushort)maxVertices );
		BinaryPrimitives.WriteUInt16LittleEndian( span[10..], (ushort)maxTriangles );
		BinaryPrimitives.WriteUInt32LittleEndian( span[12..], CookedMeshlets.IndicesInOrder | (hasLevels ? CookedMeshlets.HasLevels : 0) );
		BinaryPrimitives.WriteInt32LittleEndian( span[16..], ranges.Count );
		BinaryPrimitives.WriteInt32LittleEndian( span[20..], rangesAt );
		BinaryPrimitives.WriteInt32LittleEndian( span[24..], (int)(records.Length / CookedMeshlets.RecordBytes) );
		BinaryPrimitives.WriteInt32LittleEndian( span[28..], recordsAt );
		BinaryPrimitives.WriteInt32LittleEndian( span[32..], levelCount );
		BinaryPrimitives.WriteInt32LittleEndian( span[36..], levelsAt );
		BinaryPrimitives.WriteInt32LittleEndian( span[40..], levelIndices.Count );
		BinaryPrimitives.WriteInt32LittleEndian( span[44..], levelIndicesAt );
		if ( lods is { } config )
		{
			BinaryPrimitives.WriteInt32LittleEndian( span[48..], config.MaxLevels );
			BinaryPrimitives.WriteSingleLittleEndian( span[52..], config.Ratio );
			BinaryPrimitives.WriteSingleLittleEndian( span[56..], config.KeepRatio );
			BinaryPrimitives.WriteInt32LittleEndian( span[60..], config.MinTriangles );
			BinaryPrimitives.WriteInt32LittleEndian( span[64..], config.MinRangeTriangles );
			BinaryPrimitives.WriteSingleLittleEndian( span[68..], config.NormalWeight );
			BinaryPrimitives.WriteSingleLittleEndian( span[72..], config.ColorWeight );
		}

		for ( int i = 0; i < ranges.Count; i++ )
		{
			var at = span[(rangesAt + i * CookedMeshlets.RangeBytes)..];
			var r = ranges[i];
			BinaryPrimitives.WriteInt32LittleEndian( at, r.IndexBuffer );
			BinaryPrimitives.WriteInt32LittleEndian( at[4..], r.VertexBuffer );
			BinaryPrimitives.WriteInt32LittleEndian( at[8..], r.Start );
			BinaryPrimitives.WriteInt32LittleEndian( at[12..], r.Count );
			BinaryPrimitives.WriteInt32LittleEndian( at[16..], r.BaseVertex );
			BinaryPrimitives.WriteInt32LittleEndian( at[20..], r.First );
			BinaryPrimitives.WriteInt32LittleEndian( at[24..], r.Records );
			BinaryPrimitives.WriteUInt32LittleEndian( at[28..], r.Levels ? CookedMeshlets.RangeLevels : 0 );
			BinaryPrimitives.WriteInt32LittleEndian( at[32..], r.FirstLevel );
			BinaryPrimitives.WriteInt32LittleEndian( at[36..], r.LevelCount );
		}

		records.ToArray().CopyTo( span[recordsAt..] );
		levels.ToArray().CopyTo( span[levelsAt..] );
		System.Runtime.InteropServices.MemoryMarshal.AsBytes( levelIndices.ToArray().AsSpan() ).CopyTo( span[levelIndicesAt..] );
		return (indexData, block);
	}
}

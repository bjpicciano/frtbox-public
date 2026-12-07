using System;
using System.IO;
using System.Runtime.InteropServices;
using Frtbox.Import.Meshes;

namespace Frtbox.Backend.Tools.MeshFiles;

// The mesh file "Create Scene Mesh" reads, as CSourcePolygonMesh (tools/SourcePolygonMesh.def). DMX has no reader.
internal sealed unsafe class SourcePolygonMesh : NativeObject
{
	static readonly Sandbox.Diagnostics.Logger log = new( "MeshFiles" );

	MeshPolygons mesh;

	public bool LoadMeshFile( string path )
	{
		mesh = null;
		try
		{
			var read = MeshPolygons.Read( path );
			if ( read.FaceSizes.Count == 0 ) return false;
			mesh = read;
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException or DllNotFoundException )
		{
			log.Warning( $"{path} wasn't read as polygons: {e.Message}" );
			return false;
		}
	}

	public int NumVertices => mesh?.Positions.Count ?? 0;
	public int NumFaces => mesh?.FaceSizes.Count ?? 0;
	public int NumFaceVertices => mesh?.Indices.Count ?? 0;
	public int NumFaceGroups => mesh?.Materials.Count ?? 0;
	public bool HasTexCoords => mesh?.HasTexCoords ?? false;
	public bool HasNormals => mesh?.HasNormals ?? false;
	public bool HasColors => mesh?.HasColors ?? false;

	public string FaceGroupMaterial( int group ) => mesh is not null && (uint)group < (uint)mesh.Materials.Count ? mesh.Materials[group] : "";

	// The caller sizes each buffer from the counts above and passes null for a stream the file lacks.
	public bool CopyPolygons( IntPtr positions, IntPtr faceSizes, IntPtr groups, IntPtr indices, IntPtr texcoords, IntPtr normals, IntPtr colors )
	{
		if ( mesh is null || positions == IntPtr.Zero || faceSizes == IntPtr.Zero || groups == IntPtr.Zero || indices == IntPtr.Zero ) return false;

		int corners = mesh.Indices.Count;
		CollectionsMarshal.AsSpan( mesh.Positions ).CopyTo( new Span<System.Numerics.Vector3>( (void*)positions, mesh.Positions.Count ) );
		CollectionsMarshal.AsSpan( mesh.FaceSizes ).CopyTo( new Span<int>( (void*)faceSizes, mesh.FaceSizes.Count ) );
		CollectionsMarshal.AsSpan( mesh.FaceMaterials ).CopyTo( new Span<int>( (void*)groups, mesh.FaceMaterials.Count ) );
		CollectionsMarshal.AsSpan( mesh.Indices ).CopyTo( new Span<int>( (void*)indices, corners ) );
		if ( texcoords != IntPtr.Zero ) CollectionsMarshal.AsSpan( mesh.TexCoords ).CopyTo( new Span<System.Numerics.Vector2>( (void*)texcoords, corners ) );
		if ( normals != IntPtr.Zero ) CollectionsMarshal.AsSpan( mesh.Normals ).CopyTo( new Span<System.Numerics.Vector3>( (void*)normals, corners ) );
		if ( colors != IntPtr.Zero )
		{
			var to = new Span<Color32>( (void*)colors, corners );
			for ( int i = 0; i < corners; i++ )
			{
				var c = System.Numerics.Vector4.Clamp( mesh.Colors[i], System.Numerics.Vector4.Zero, System.Numerics.Vector4.One ) * 255f;
				to[i] = new Color32( (byte)MathF.Round( c.X ), (byte)MathF.Round( c.Y ), (byte)MathF.Round( c.Z ), (byte)MathF.Round( c.W ) );
			}
		}
		return true;
	}
}

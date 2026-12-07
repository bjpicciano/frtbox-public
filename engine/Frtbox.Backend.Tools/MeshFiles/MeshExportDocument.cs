using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Frtbox.Backend.Tools.MeshFiles;

// The meshes "Export Mesh" writes, as CMeshExportDocument (tools/MeshExportDocument.def). DMX has no writer.
internal sealed unsafe class MeshExportDocument : NativeObject
{
	internal sealed class Mesh
	{
		public string Name;
		public System.Numerics.Vector3[] Positions;

		// Per corner.
		public int[] Vertices;
		public System.Numerics.Vector3[] Normals;
		public System.Numerics.Vector2[] TexCoords;
		public Color32[] Colors;

		public readonly List<(string Material, List<int[]> Faces)> FaceSets = [];
	}

	readonly List<Mesh> meshes = [];

	public void AddMesh( string name, int vertexCount, IntPtr positions, int cornerCount, IntPtr vertices, IntPtr normals, IntPtr uvs, IntPtr colors )
	{
		if ( vertexCount < 0 || cornerCount < 0 || positions == IntPtr.Zero || vertices == IntPtr.Zero ) return;
		meshes.Add( new Mesh
		{
			Name = string.IsNullOrWhiteSpace( name ) ? "mesh" : name,
			Positions = new ReadOnlySpan<System.Numerics.Vector3>( (void*)positions, vertexCount ).ToArray(),
			Vertices = new ReadOnlySpan<int>( (void*)vertices, cornerCount ).ToArray(),
			Normals = normals == IntPtr.Zero ? null : new ReadOnlySpan<System.Numerics.Vector3>( (void*)normals, cornerCount ).ToArray(),
			TexCoords = uvs == IntPtr.Zero ? null : new ReadOnlySpan<System.Numerics.Vector2>( (void*)uvs, cornerCount ).ToArray(),
			Colors = colors == IntPtr.Zero ? null : new ReadOnlySpan<Color32>( (void*)colors, cornerCount ).ToArray(),
		} );
	}

	// Corners of the mesh added last, -1 after each face.
	public void AddFaceSet( string name, int count, IntPtr indices )
	{
		if ( meshes.Count == 0 || count <= 0 || indices == IntPtr.Zero ) return;
		var mesh = meshes[^1];
		var faces = new List<int[]>();
		var face = new List<int>();
		foreach ( int corner in new ReadOnlySpan<int>( (void*)indices, count ) )
		{
			if ( corner >= 0 )
			{
				face.Add( corner );
				continue;
			}
			if ( face.Count >= 3 && face.TrueForAll( c => c < mesh.Vertices.Length && (uint)mesh.Vertices[c] < (uint)mesh.Positions.Length ) ) faces.Add( [.. face] );
			face.Clear();
		}
		if ( faces.Count > 0 ) mesh.FaceSets.Add( (name ?? "", faces) );
	}

	public bool Save( string path )
	{
		var written = meshes.FindAll( x => x.FaceSets.Count > 0 );
		if ( string.IsNullOrWhiteSpace( path ) || written.Count == 0 ) return false;
		var extension = Path.GetExtension( path ).ToLowerInvariant();
		if ( extension is not (".obj" or ".fbx") ) return false;

		try
		{
			using var stream = new FileStream( path, FileMode.Create, FileAccess.ReadWrite );
			if ( extension == ".fbx" )
			{
				FbxWriter.Write( stream, written );
				return true;
			}

			using var writer = new StreamWriter( stream, new UTF8Encoding( false ) ) { NewLine = "\n" };
			ObjWriter.Write( writer, written );
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException )
		{
			return false;
		}
	}
}

using System;
using System.IO;
using Frtbox.Backend.Tools.MeshFiles;

namespace EditorTests;

[TestClass]
public class MeshFilesTest
{
	// A quad and a pentagon sharing an edge, each with its own material.
	static readonly Vector3[] Positions = [new( 0, 0, 0 ), new( 32, 0, 0 ), new( 32, 32, 0 ), new( 0, 32, 0 ), new( 64, 0, 4 ), new( 72, 16, 4 ), new( 64, 32, 4 )];
	static readonly int[] Vertices = [0, 1, 2, 3, 1, 4, 5, 6, 2];
	static readonly int[][] Faces = [[0, 1, 2, 3], [4, 5, 6, 7, 8]];
	static readonly string[] Materials = ["materials/dev/a.vmat", "materials/dev/b.vmat"];

	[TestMethod]
	[DataRow( ".obj" )]
	[DataRow( ".fbx" )]
	public unsafe void AnExportedMeshImportsAsTheSamePolygons( string extension )
	{
		MeshFileBindings.Install();

		var normals = new Vector3[Vertices.Length];
		var uvs = new Vector2[Vertices.Length];
		var colors = new Color32[Vertices.Length];
		for ( int i = 0; i < Vertices.Length; i++ )
		{
			normals[i] = i < 4 ? Vector3.Up : new Vector3( 0.6f, 0, 0.8f );
			uvs[i] = new Vector2( i * 0.125f, 0.25f + i * 0.0625f );
			colors[i] = new Color32( (byte)(i * 20), 128, 255, 255 );
		}

		var path = Path.Combine( Path.GetTempPath(), $"frtbox-meshfile-{Guid.NewGuid():N}{extension}" );
		try
		{
			var document = CMeshExportDocument.Create();
			fixed ( Vector3* p = Positions, n = normals )
			fixed ( int* v = Vertices )
			fixed ( Vector2* uv = uvs )
			fixed ( Color32* c = colors )
				document.AddMesh( "plate", Positions.Length, (IntPtr)p, Vertices.Length, (IntPtr)v, (IntPtr)n, (IntPtr)uv, (IntPtr)c );
			for ( int i = 0; i < Faces.Length; i++ )
			{
				int[] set = [.. Faces[i], -1];
				fixed ( int* s = set ) document.AddFaceSet( Materials[i], set.Length, (IntPtr)s );
			}
			Assert.IsTrue( document.Save( path ), "saved" );
			document.DeleteThis();

			var source = CSourcePolygonMesh.Create();
			try
			{
				Assert.IsTrue( source.LoadMeshFile( path ), "loaded" );
				Assert.AreEqual( Positions.Length, source.GetNumVertices() );
				Assert.AreEqual( Faces.Length, source.GetNumFaces() );
				Assert.AreEqual( Vertices.Length, source.GetNumFaceVertices() );
				Assert.AreEqual( Materials.Length, source.GetNumFaceGroups() );
				Assert.IsTrue( source.HasTexCoords() && source.HasNormals() );
				// OBJ has no colour per corner
				Assert.AreEqual( extension == ".fbx", source.HasColors() );

				var readPositions = new Vector3[Positions.Length];
				var sizes = new int[Faces.Length];
				var groups = new int[Faces.Length];
				var indices = new int[Vertices.Length];
				var readUvs = new Vector2[Vertices.Length];
				var readNormals = new Vector3[Vertices.Length];
				var readColors = source.HasColors() ? new Color32[Vertices.Length] : null;
				fixed ( Vector3* p = readPositions, n = readNormals )
				fixed ( int* s = sizes, g = groups, ix = indices )
				fixed ( Vector2* uv = readUvs )
				fixed ( Color32* c = readColors )
					Assert.IsTrue( source.CopyPolygons( (IntPtr)p, (IntPtr)s, (IntPtr)g, (IntPtr)ix, (IntPtr)uv, (IntPtr)n, (IntPtr)c ), "copied" );

				int corner = 0;
				for ( int face = 0; face < Faces.Length; face++ )
				{
					Assert.AreEqual( Faces[face].Length, sizes[face], $"face {face}'s size" );
					Assert.AreEqual( Materials[face], source.GetFaceGroupMaterial( groups[face] ), $"face {face}'s material" );
					foreach ( int exported in Faces[face] )
					{
						Assert.IsTrue( readPositions[indices[corner]].AlmostEqual( Positions[Vertices[exported]], 1e-4f ), $"corner {corner}: {readPositions[indices[corner]]}" );
						Assert.IsTrue( readNormals[corner].AlmostEqual( normals[exported], 1e-4f ), $"corner {corner}'s normal: {readNormals[corner]}" );
						// The file's V runs up, as the exporter is handed it; an import's runs down
						Assert.IsTrue( readUvs[corner].AlmostEqual( new Vector2( uvs[exported].x, 1 - uvs[exported].y ), 1e-5f ), $"corner {corner}'s texcoord: {readUvs[corner]}" );
						if ( readColors is not null ) Assert.AreEqual( colors[exported], readColors[corner], $"corner {corner}'s colour" );
						corner++;
					}
				}
			}
			finally
			{
				source.DeleteThis();
			}
		}
		finally
		{
			File.Delete( path );
		}
	}
}

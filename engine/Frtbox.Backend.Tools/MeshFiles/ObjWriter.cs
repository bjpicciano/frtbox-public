using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Frtbox.Import;

namespace Frtbox.Backend.Tools.MeshFiles;

// Y-up in the scene's units, an object per mesh and a usemtl per face set: what MeshPolygons.ReadObj and ObjMeshLoader read back. OBJ has no colour per corner, so colours are left out.
internal static class ObjWriter
{
	public static void Write( TextWriter writer, IReadOnlyList<MeshExportDocument.Mesh> meshes )
	{
		var texCoords = new Dictionary<System.Numerics.Vector2, int>();
		var normals = new Dictionary<System.Numerics.Vector3, int>();
		int firstVertex = 1;
		var line = new StringBuilder();

		foreach ( var mesh in meshes )
		{
			writer.WriteLine( $"o {mesh.Name}" );
			foreach ( var position in mesh.Positions )
			{
				var p = Coordinates.ToYUp( position );
				writer.WriteLine( $"v {F( p.X )} {F( p.Y )} {F( p.Z )}" );
			}

			int corners = mesh.Vertices.Length;
			var texCoordOf = new int[corners];
			var normalOf = new int[corners];
			for ( int i = 0; i < corners; i++ )
			{
				if ( mesh.TexCoords is not null && !texCoords.TryGetValue( mesh.TexCoords[i], out texCoordOf[i] ) )
				{
					texCoords[mesh.TexCoords[i]] = texCoordOf[i] = texCoords.Count + 1;
					writer.WriteLine( $"vt {F( mesh.TexCoords[i].X )} {F( mesh.TexCoords[i].Y )}" );
				}
				if ( mesh.Normals is not null && !normals.TryGetValue( mesh.Normals[i], out normalOf[i] ) )
				{
					normals[mesh.Normals[i]] = normalOf[i] = normals.Count + 1;
					var n = Coordinates.ToYUp( mesh.Normals[i] );
					writer.WriteLine( $"vn {F( n.X )} {F( n.Y )} {F( n.Z )}" );
				}
			}

			foreach ( var (material, faces) in mesh.FaceSets )
			{
				if ( material.Length > 0 ) writer.WriteLine( $"usemtl {material}" );
				foreach ( var face in faces )
				{
					line.Clear().Append( 'f' );
					foreach ( int corner in face )
					{
						line.Append( ' ' ).Append( firstVertex + mesh.Vertices[corner] );
						if ( mesh.TexCoords is not null || mesh.Normals is not null ) line.Append( '/' );
						if ( mesh.TexCoords is not null ) line.Append( texCoordOf[corner] );
						if ( mesh.Normals is not null ) line.Append( '/' ).Append( normalOf[corner] );
					}
					writer.WriteLine( line );
				}
			}
			firstVertex += mesh.Positions.Length;
		}
	}

	static string F( float v ) => v.ToString( "R", CultureInfo.InvariantCulture );
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Frtbox.Import;

namespace Frtbox.Backend.Tools.MeshFiles;

// Binary FBX 7.4, as s&box exports and every Blender imports (its older importer refuses ASCII): Y-up, the scene's units declared as inches, a model with its geometry per mesh and a material per face set name.
internal static class FbxWriter
{
	const int Version = 7400;

	sealed class Node( string name, params object[] properties )
	{
		public readonly string Name = name;
		public readonly object[] Properties = properties;
		public readonly List<Node> Children = [];

		public Node Add( string name, params object[] properties )
		{
			Children.Add( new Node( name, properties ) );
			return this;
		}

		public Node Add( Node child )
		{
			Children.Add( child );
			return this;
		}
	}

	public static void Write( Stream stream, IReadOnlyList<MeshExportDocument.Mesh> meshes )
	{
		var materials = meshes.SelectMany( m => m.FaceSets ).Select( s => s.Material ).Distinct().ToList();
		long Geometry( int mesh ) => 1000 + mesh * 2L;
		long Model( int mesh ) => 1001 + mesh * 2L;
		long Material( string name ) => 1000 + meshes.Count * 2L + materials.IndexOf( name );

		var settings = new Node( "Properties70" );
		foreach ( var (name, value) in new[] { ("UpAxis", 1), ("UpAxisSign", 1), ("FrontAxis", 2), ("FrontAxisSign", 1), ("CoordAxis", 0), ("CoordAxisSign", 1), ("OriginalUpAxis", -1), ("OriginalUpAxisSign", 1) } )
			settings.Add( "P", name, "int", "Integer", "", value );
		// Centimetres per unit
		settings.Add( "P", "UnitScaleFactor", "double", "Number", "", 2.54 ).Add( "P", "OriginalUnitScaleFactor", "double", "Number", "", 2.54 );

		var definitions = new Node( "Definitions" ).Add( "Version", 100 ).Add( "Count", 1 + meshes.Count * 2 + materials.Count )
			.Add( new Node( "ObjectType", "GlobalSettings" ).Add( "Count", 1 ) )
			.Add( new Node( "ObjectType", "Geometry" ).Add( "Count", meshes.Count ) )
			.Add( new Node( "ObjectType", "Model" ).Add( "Count", meshes.Count ) );
		if ( materials.Count > 0 ) definitions.Add( new Node( "ObjectType", "Material" ).Add( "Count", materials.Count ) );

		var objects = new Node( "Objects" );
		var connections = new Node( "Connections" );
		for ( int i = 0; i < meshes.Count; i++ )
		{
			objects.Add( GeometryNode( meshes[i], Geometry( i ) ) );
			objects.Add( new Node( "Model", Model( i ), Name( meshes[i].Name, "Model" ), "Mesh" ).Add( "Version", 232 )
				.Add( new Node( "Properties70" ).Add( "P", "Lcl Translation", "Lcl Translation", "", "A", 0.0, 0.0, 0.0 ) )
				.Add( "Shading", true ).Add( "Culling", "CullingOff" ) );
			connections.Add( "C", "OO", Model( i ), 0L ).Add( "C", "OO", Geometry( i ), Model( i ) );
			// A face's material is its index among these, in this order
			foreach ( var (material, _) in meshes[i].FaceSets ) connections.Add( "C", "OO", Material( material ), Model( i ) );
		}
		foreach ( var material in materials )
			objects.Add( new Node( "Material", Material( material ), Name( material, "Material" ), "" ).Add( "Version", 102 ).Add( "ShadingModel", "lambert" ).Add( "MultiLayer", 0 )
				.Add( new Node( "Properties70" ).Add( "P", "DiffuseColor", "Color", "", "A", 0.8, 0.8, 0.8 ) ) );

		Node[] file =
		[
			new Node( "FBXHeaderExtension" ).Add( "FBXHeaderVersion", 1003 ).Add( "FBXVersion", Version ).Add( "EncryptionType", 0 ).Add( "Creator", "f&rtbox" ),
			new Node( "FileId", FileId ),
			new Node( "CreationTime", "1970-01-01 10:00:00:000" ),
			new Node( "Creator", "f&rtbox" ),
			new Node( "GlobalSettings" ).Add( "Version", 1000 ).Add( settings ),
			new Node( "Documents" ).Add( "Count", 1 ).Add( new Node( "Document", 1L, "", "Scene" ).Add( "RootNode", 0L ) ),
			new Node( "References" ),
			definitions,
			objects,
			connections,
		];

		using var writer = new BinaryWriter( stream, Encoding.UTF8, leaveOpen: true );
		writer.Write( "Kaydara FBX Binary  \0\x1a\0"u8 );
		writer.Write( Version );
		foreach ( var node in file ) Write( writer, node );
		writer.Write( new byte[13] );

		writer.Write( FooterId );
		writer.Write( 0 );
		writer.Flush();
		int padding = (int)( 16 - stream.Position % 16 );
		writer.Write( new byte[padding] );
		writer.Write( Version );
		writer.Write( new byte[120] );
		writer.Write( FooterMagic );
	}

	// The file id, the creation time above and the footer id are one set: readers that check the footer derive it from the other two.
	static readonly byte[] FileId = [0x28, 0xb3, 0x2a, 0xeb, 0xb6, 0x24, 0xcc, 0xc2, 0xbf, 0xc8, 0xb0, 0x2a, 0xa9, 0x2b, 0xfc, 0xf1];
	static readonly byte[] FooterId = [0xfa, 0xbc, 0xab, 0x09, 0xd0, 0xc8, 0xd4, 0x66, 0xb1, 0x76, 0xfb, 0x83, 0x1c, 0xf7, 0x26, 0x7e];
	static readonly byte[] FooterMagic = [0xf8, 0x5a, 0x8c, 0x6a, 0xde, 0xf5, 0xd9, 0x7e, 0xec, 0xe9, 0x0c, 0xe3, 0x75, 0x8f, 0x29, 0x0b];

	static Node GeometryNode( MeshExportDocument.Mesh mesh, long id )
	{
		// Corners in the order the polygons list them, which is the order of every per-corner layer
		var corners = new List<int>();
		var polygonVertices = new List<int>();
		var faceMaterials = new List<int>();
		for ( int set = 0; set < mesh.FaceSets.Count; set++ )
		{
			foreach ( var face in mesh.FaceSets[set].Faces )
			{
				faceMaterials.Add( set );
				for ( int j = 0; j < face.Length; j++ )
				{
					corners.Add( face[j] );
					int vertex = mesh.Vertices[face[j]];
					// The last index of a polygon is stored as its complement
					polygonVertices.Add( j == face.Length - 1 ? ~vertex : vertex );
				}
			}
		}

		var geometry = new Node( "Geometry", id, Name( mesh.Name, "Geometry" ), "Mesh" )
			.Add( "Vertices", mesh.Positions.Select( Coordinates.ToYUp ).SelectMany( p => new double[] { p.X, p.Y, p.Z } ).ToArray() )
			.Add( "PolygonVertexIndex", polygonVertices.ToArray() )
			.Add( "GeometryVersion", 124 );

		var layer = new Node( "Layer", 0 ).Add( "Version", 100 );
		Node Element( string type, string name, string mapping, string reference )
		{
			layer.Add( new Node( "LayerElement" ).Add( "Type", type ).Add( "TypedIndex", 0 ) );
			var element = new Node( type, 0 ).Add( "Version", 101 ).Add( "Name", name ).Add( "MappingInformationType", mapping ).Add( "ReferenceInformationType", reference );
			geometry.Add( element );
			return element;
		}

		if ( mesh.Normals is not null )
			Element( "LayerElementNormal", "", "ByPolygonVertex", "Direct" ).Add( "Normals", corners.Select( c => Coordinates.ToYUp( mesh.Normals[c] ) ).SelectMany( n => new double[] { n.X, n.Y, n.Z } ).ToArray() );

		Element( "LayerElementMaterial", "", "ByPolygon", "IndexToDirect" ).Add( "Materials", faceMaterials.ToArray() );

		// Left out where every corner is white, which is what a mesh without colours reads as
		if ( mesh.Colors is not null && corners.Exists( c => mesh.Colors[c].RawInt != uint.MaxValue ) )
		{
			var (values, indices) = Indexed( corners.Select( c => mesh.Colors[c] ), c => [c.r / 255.0, c.g / 255.0, c.b / 255.0, c.a / 255.0] );
			Element( "LayerElementColor", "", "ByPolygonVertex", "IndexToDirect" ).Add( "Colors", values ).Add( "ColorIndex", indices );
		}

		if ( mesh.TexCoords is not null )
		{
			var (values, indices) = Indexed( corners.Select( c => mesh.TexCoords[c] ), uv => [uv.X, uv.Y] );
			Element( "LayerElementUV", "UVMap", "ByPolygonVertex", "IndexToDirect" ).Add( "UV", values ).Add( "UVIndex", indices );
		}

		return geometry.Add( layer );
	}

	static (double[] Values, int[] Indices) Indexed<T>( IEnumerable<T> corners, Func<T, double[]> components )
	{
		var indexOf = new Dictionary<T, int>();
		var values = new List<double>();
		var indices = new List<int>();
		foreach ( var value in corners )
		{
			if ( !indexOf.TryGetValue( value, out int index ) )
			{
				indexOf[value] = index = indexOf.Count;
				values.AddRange( components( value ) );
			}
			indices.Add( index );
		}
		return ([.. values], [.. indices]);
	}

	// An object's name and class, as binary FBX joins them.
	static string Name( string name, string type ) => $"{name}\0\x01{type}";

	static void Write( BinaryWriter writer, Node node )
	{
		var stream = writer.BaseStream;
		long start = stream.Position;
		writer.Write( 0u );
		writer.Write( (uint)node.Properties.Length );
		writer.Write( 0u );
		var name = Encoding.ASCII.GetBytes( node.Name );
		writer.Write( (byte)name.Length );
		writer.Write( name );

		long propertiesStart = stream.Position;
		foreach ( var property in node.Properties )
		{
			switch ( property )
			{
				case bool v: writer.Write( (byte)'C' ); writer.Write( v ); break;
				case int v: writer.Write( (byte)'I' ); writer.Write( v ); break;
				case long v: writer.Write( (byte)'L' ); writer.Write( v ); break;
				case double v: writer.Write( (byte)'D' ); writer.Write( v ); break;
				case string v:
					var text = Encoding.UTF8.GetBytes( v );
					writer.Write( (byte)'S' ); writer.Write( text.Length ); writer.Write( text );
					break;
				case byte[] v: writer.Write( (byte)'R' ); writer.Write( v.Length ); writer.Write( v ); break;
				// An array's length, its encoding (0: not compressed) and its size in bytes
				case int[] v:
					writer.Write( (byte)'i' ); writer.Write( v.Length ); writer.Write( 0 ); writer.Write( v.Length * sizeof( int ) );
					foreach ( int x in v ) writer.Write( x );
					break;
				case double[] v:
					writer.Write( (byte)'d' ); writer.Write( v.Length ); writer.Write( 0 ); writer.Write( v.Length * sizeof( double ) );
					foreach ( double x in v ) writer.Write( x );
					break;
				default: throw new NotSupportedException( property.GetType().Name );
			}
		}
		long propertiesEnd = stream.Position;

		foreach ( var child in node.Children ) Write( writer, child );
		// A null record ends a list of children, and stands for the list in a node that has nothing at all
		if ( node.Children.Count > 0 || node.Properties.Length == 0 ) writer.Write( new byte[13] );

		long end = stream.Position;
		stream.Position = start;
		writer.Write( (uint)end );
		stream.Position = start + 8;
		writer.Write( (uint)( propertiesEnd - propertiesStart ) );
		stream.Position = end;
	}
}

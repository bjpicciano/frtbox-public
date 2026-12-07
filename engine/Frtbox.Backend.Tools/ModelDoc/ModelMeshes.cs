using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Frtbox.Backend.Tools.Bindings.ModelDoc;

namespace Frtbox.Backend.Tools.ModelDoc;

internal sealed unsafe class ModelMesh : NativeObject, ICModelMesh
{
	public int VertexCount;
	public Vector3[] Positions = [];
	public Vector3[] Normals;
	public Vector2[] TexCoords;
	public readonly List<string> FaceGroups = [];
	public readonly List<(int Group, int[] Vertices)> Faces = [];

	void ICModelMesh.DeleteThis() { }

	void ICModelMesh.AddVertices( int nNumVertices )
	{
		if ( nNumVertices <= 0 ) return;
		VertexCount += nNumVertices;
		if ( Positions.Length < VertexCount ) Array.Resize( ref Positions, VertexCount );
	}

	void ICModelMesh.AddFaceGroup( string pMaterialName ) => FaceGroups.Add( pMaterialName ?? "" );

	void ICModelMesh.SetPositions( IntPtr pPositions, int nNumPositions )
	{
		if ( pPositions == IntPtr.Zero || nNumPositions <= 0 ) return;
		if ( Positions.Length < nNumPositions ) Array.Resize( ref Positions, nNumPositions );
		new ReadOnlySpan<Vector3>( (void*)pPositions, nNumPositions ).CopyTo( Positions );
	}

	void ICModelMesh.SetNormals( IntPtr pNormals, int nNumNormals ) => Normals = pNormals == IntPtr.Zero || nNumNormals <= 0 ? null : new ReadOnlySpan<Vector3>( (void*)pNormals, nNumNormals ).ToArray();

	void ICModelMesh.SetTexCoords( IntPtr pTexCoords, int nNumTexCoords ) => TexCoords = pTexCoords == IntPtr.Zero || nNumTexCoords <= 0 ? null : new ReadOnlySpan<Vector2>( (void*)pTexCoords, nNumTexCoords ).ToArray();

	void ICModelMesh.AddFace( int nGroupIndex, IntPtr pVertices, int nNumVertices )
	{
		if ( pVertices == IntPtr.Zero || nNumVertices < 3 ) return;
		Faces.Add( (nGroupIndex, new ReadOnlySpan<int>( (void*)pVertices, nNumVertices ).ToArray()) );
	}

	sealed class Factory : ICModelMeshStatic
	{
		ICModelMesh ICModelMeshStatic.Create() => new ModelMesh();
	}
}

// Laid out as s&box's editor writes models from meshes (a modeldoc30 .vmdl in kv3 text).
internal sealed class ModelDocWriter : IModelDocStatic
{
	const string Header = "<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:modeldoc30:version{8c2d7a91-9c42-4bf0-883a-5a3b1762d4f1} -->";

	bool IModelDocStatic.CreateModelFromMesh( string pVmdlFileFullPath, ICModelMesh pMesh )
		=> pMesh is ModelMesh mesh && Write( pVmdlFileFullPath, [(mesh, "Mesh")], mesh: true, hull: false );

	bool IModelDocStatic.CreateModelFromMeshes( string pVmdlFileFullPath, IntPtr pMeshes, int nMeshCount )
	{
		var meshes = Meshes( pMeshes, nMeshCount, IntPtr.Zero );
		return meshes is not null && Write( pVmdlFileFullPath, meshes, mesh: true, hull: false );
	}

	bool IModelDocStatic.CreateModelFromMeshesWithCollision( string pVmdlFileFullPath, IntPtr pMeshes, IntPtr pCollisionTypes, int nMeshCount )
	{
		var meshes = Meshes( pMeshes, nMeshCount, pCollisionTypes );
		return meshes is not null && Write( pVmdlFileFullPath, meshes, meshes.Exists( x => x.Hint == "Mesh" ), meshes.Exists( x => x.Hint == "Hull" ) );
	}

	bool IModelDocStatic.CreateModelFromMeshFile( string pVmdlFileFullPath, string meshRelativePath, string material )
	{
		var text = new StringBuilder();
		Begin( text );
		text.Append( "\t\t\t{\n\t\t\t\t_class = \"MaterialGroupList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
		text.Append( $"\t\t\t\t\t{{\n\t\t\t\t\t\t_class = \"DefaultMaterialGroup\"\n\t\t\t\t\t\tremaps = [  ]\n\t\t\t\t\t\tuse_global_default = true\n\t\t\t\t\t\tglobal_default_material = {Quote( material )}\n\t\t\t\t\t}},\n" );
		text.Append( "\t\t\t\t]\n\t\t\t},\n" );
		text.Append( "\t\t\t{\n\t\t\t\t_class = \"RenderMeshList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
		text.Append( $"\t\t\t\t\t{{\n\t\t\t\t\t\t_class = \"RenderMeshFile\"\n\t\t\t\t\t\tfilename = {Quote( meshRelativePath )}\n\t\t\t\t\t}},\n" );
		text.Append( "\t\t\t\t]\n\t\t\t},\n" );
		Physics( text, mesh: false, hull: true );
		End( text );
		return Save( pVmdlFileFullPath, text );
	}

	// Physics hint: 0 none, 1 mesh, 2 hull.
	static unsafe List<(ModelMesh Mesh, string Hint)> Meshes( IntPtr pMeshes, int count, IntPtr pCollisionTypes )
	{
		if ( pMeshes == IntPtr.Zero || count <= 0 ) return null;
		var meshes = new List<(ModelMesh, string)>( count );
		for ( int i = 0; i < count; i++ )
		{
			if ( Handles.Get<ModelMesh>( ((IntPtr*)pMeshes)[i] ) is not { } mesh ) continue;
			var hint = pCollisionTypes == IntPtr.Zero ? "Mesh" : ((int*)pCollisionTypes)[i] switch { 0 => "None", 1 => "Mesh", 2 => "Hull", _ => "Mesh" };
			meshes.Add( (mesh, hint) );
		}
		return meshes.Count > 0 ? meshes : null;
	}

	static bool Write( string path, List<(ModelMesh Mesh, string Hint)> meshes, bool mesh, bool hull )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return false;
		var text = new StringBuilder();
		Begin( text );
		Physics( text, mesh, hull );
		text.Append( "\t\t\t{\n\t\t\t\t_class = \"RenderMeshList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
		foreach ( var (m, hint) in meshes ) RenderMesh( text, m, hint );
		text.Append( "\t\t\t\t]\n\t\t\t},\n" );
		End( text );
		return Save( path, text );
	}

	internal static void Begin( StringBuilder text ) => text.Append( Header ).Append( "\n{\n\trootNode = \n\t{\n\t\t_class = \"RootNode\"\n\t\tchildren = \n\t\t[\n" );

	internal static void End( StringBuilder text ) => text.Append( "\t\t]\n\t\tmodel_archetype = \"\"\n\t\tprimary_associated_entity = \"\"\n\t\tanim_graph_name = \"\"\n\t\tanimation_graph_name = resource:\"\"\n\t\tskeleton_name = resource:\"\"\n\t\tbase_model_name = \"\"\n\t}\n}" );

	static void Physics( StringBuilder text, bool mesh, bool hull )
	{
		if ( !mesh && !hull ) return;
		text.Append( "\t\t\t{\n\t\t\t\t_class = \"PhysicsShapeList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
		const string common = "\t\t\t\t\t\tparent_bone = \"\"\n\t\t\t\t\t\tsurface_prop = \"default\"\n\t\t\t\t\t\tcollision_tags = \"solid\"\n";
		if ( mesh ) text.Append( "\t\t\t\t\t{\n\t\t\t\t\t\t_class = \"PhysicsMeshFromRender\"\n" ).Append( common ).Append( "\t\t\t\t\t},\n" );
		if ( hull ) text.Append( "\t\t\t\t\t{\n\t\t\t\t\t\t_class = \"PhysicsHullFromRender\"\n" ).Append( common ).Append( "\t\t\t\t\t\timport_mode = \"HullPerElement\"\n\t\t\t\t\t},\n" );
		text.Append( "\t\t\t\t]\n\t\t\t},\n" );
	}

	static void RenderMesh( StringBuilder text, ModelMesh m, string hint )
	{
		const string t = "\t\t\t\t\t\t\t";
		text.Append( "\t\t\t\t\t{\n\t\t\t\t\t\t_class = \"RenderPrimitiveMesh\"\n" );
		text.Append( $"\t\t\t\t\t\tphysics_hint = \"{hint}\"\n\t\t\t\t\t\tmesh = \n\t\t\t\t\t\t{{\n" );

		var positions = m.Positions.AsSpan( 0, Math.Min( m.VertexCount, m.Positions.Length ) ).ToArray();
		text.Append( $"{t}vertices_stream_data = \n{t}{{\n{t}\tnum_values = {positions.Length}\n{t}\tstreams = \n{t}\t[\n" );
		Stream( text, "position", "position_3d", positions.Length, i => Vector( positions[i] ) );
		text.Append( $"{t}\t]\n{t}}}\n" );

		var faceVertices = 0;
		foreach ( var f in m.Faces ) faceVertices += f.Vertices.Length;
		text.Append( $"{t}face_vertices_stream_data = \n{t}{{\n{t}\tnum_values = {faceVertices}\n{t}\tstreams = \n{t}\t[\n" );
		if ( m.Normals is { } normals ) Stream( text, "normal", "normal_3d", Math.Min( faceVertices, normals.Length ), i => Vector( normals[i] ) );
		if ( m.TexCoords is { } uvs ) Stream( text, "texcoord", "texcoord_2d", Math.Min( faceVertices, uvs.Length ), i => $"[ {Number( uvs[i].x )}, {Number( uvs[i].y )} ]" );
		text.Append( $"{t}\t]\n{t}}}\n" );

		text.Append( $"{t}face_groups = \n{t}[\n" );
		foreach ( var group in m.FaceGroups ) text.Append( $"{t}\t{Quote( group )},\n" );
		text.Append( $"{t}]\n{t}faces = \n{t}[\n" );
		foreach ( var (group, vertices) in m.Faces )
		{
			text.Append( $"{t}\t{{\n{t}\t\tgroup_index = {group}\n" );
			// Up to four indices on the line; more go on rows of four under it
			if ( vertices.Length <= 4 ) text.Append( $"{t}\t\tvertices = [ {string.Join( ", ", vertices )} ]\n" );
			else
			{
				text.Append( $"{t}\t\tvertices = \n{t}\t\t[\n" );
				for ( int i = 0; i < vertices.Length; i += 4 ) text.Append( $"{t}\t\t\t{string.Join( ", ", vertices.Skip( i ).Take( 4 ) )},\n" );
				text.Append( $"{t}\t\t]\n" );
			}
			text.Append( $"{t}\t}},\n" );
		}
		text.Append( $"{t}]\n" );
		text.Append( "\t\t\t\t\t\t}\n\t\t\t\t\t},\n" );
	}

	static void Stream( StringBuilder text, string name, string type, int count, Func<int, string> value )
	{
		const string t = "\t\t\t\t\t\t\t\t\t";
		text.Append( $"{t}{{\n{t}\tname = \"{name}\"\n{t}\ttype = \"{type}\"\n{t}\tvalues = \n{t}\t[\n" );
		for ( int i = 0; i < count; i++ ) text.Append( $"{t}\t\t{value( i )},\n" );
		text.Append( $"{t}\t]\n{t}}},\n" );
	}

	static string Vector( Vector3 v ) => $"[ {Number( v.x )}, {Number( v.y )}, {Number( v.z )} ]";

	// As modeldoc writes a float: six decimals of its exact value, trailing zeros dropped but one.
	internal static string Number( float v ) => (MathF.Abs( v ) < 5e-7f ? 0d : (double)v).ToString( "0.0#####", CultureInfo.InvariantCulture );

	internal static string Quote( string s ) => "\"" + (s ?? "").Replace( "\\", "/" ).Replace( "\"", "\\\"" ) + "\"";

	internal static bool Save( string path, StringBuilder text )
	{
		try
		{
			Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( path ) ) );
			File.WriteAllText( path, text.ToString().Replace( "\n", "\r\n" ), new UTF8Encoding( false ) );
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException )
		{
			return false;
		}
	}
}

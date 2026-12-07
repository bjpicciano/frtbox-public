using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Frtbox.Backend.Tools.Bindings.ModelDoc;
using Frtbox.Import.Meshes;

namespace Frtbox.Backend.Tools.ModelDoc;

// The model document the "Create Model" dialogs fill from mesh files, saved as the modeldoc .vmdl s&box's editor writes for the same choices.
internal sealed class ModelDocument : NativeObject, ICModelDoc
{
	sealed class MeshFile
	{
		public string Class;
		public string Name;
		public string FileName;
		public float ImportScale = 1;
	}

	internal sealed class MaterialGroup : NativeObject, ICModelDocDefaultMaterialGroup
	{
		public readonly List<(string From, string To)> Remaps = [];
		public bool UseGlobalDefault;
		public string GlobalDefault = "materials/default.vmat";

		int ICModelDocDefaultMaterialGroup.AddRemap( string pFrom, string pTo )
		{
			Remaps.Add( (pFrom ?? "", pTo ?? "") );
			return Remaps.Count - 1;
		}

		int ICModelDocDefaultMaterialGroup.FindReplacementIndex( string pFromMaterial ) => Remaps.FindIndex( x => string.Equals( x.From, pFromMaterial, StringComparison.OrdinalIgnoreCase ) );

		void ICModelDocDefaultMaterialGroup.SetHasGlobalDefault( bool bValue ) => UseGlobalDefault = bValue;
	}

	readonly List<MeshFile> renderFiles = [];
	readonly List<MeshFile> physicsFiles = [];
	readonly List<(float Threshold, string Mesh)> lods = [];
	readonly List<(string Name, string FileName, int Take)> animations = [];
	MaterialGroup materials;
	bool hullFromRender, meshFromRender;

	void ICModelDoc.DeleteThis() { }

	protected override void OnFree() => materials?.Free();

	// A mesh file's render mesh, and a sequence for each of its takes that moves a bone.
	internal bool InitFromMesh( string filename )
	{
		if ( string.IsNullOrWhiteSpace( filename ) ) return false;
		renderFiles.Add( new MeshFile { Class = "RenderMeshFile", FileName = filename } );
		if ( Read( filename ) is not { Bones.Count: > 0 } scene ) return true;
		for ( int i = 0; i < scene.Takes.Count; i++ )
			if ( scene.Takes[i].Tracks.Count > 0 ) animations.Add( (scene.Takes[i].Name is { Length: > 0 } name ? name : $"take{i}", filename, i) );
		return true;
	}

	void ICModelDoc.AddRenderMeshFile( string pFilename, int nLod )
	{
		var file = new MeshFile { Class = "RenderMeshFile", FileName = pFilename ?? "" };
		renderFiles.Add( file );
		if ( nLod < 0 ) return;
		file.Name = $"LOD{nLod}";
		lods.Add( (nLod * 50.0f, file.Name) );
	}

	void ICModelDoc.AddPhysicsMeshFile( string pFilename ) => physicsFiles.Add( new MeshFile { Class = "PhysicsMeshFile", FileName = pFilename ?? "" } );

	void ICModelDoc.AddPhysicsHullFile( string pFilename ) => physicsFiles.Add( new MeshFile { Class = "PhysicsHullFile", FileName = pFilename ?? "" } );

	void ICModelDoc.AddPhysicsHullFromRender() => hullFromRender = true;

	void ICModelDoc.AddPhysicsMeshFromRender() => meshFromRender = true;

	void ICModelDoc.SetImportScale( float flScale )
	{
		foreach ( var file in renderFiles ) file.ImportScale = flScale;
		foreach ( var file in physicsFiles ) file.ImportScale = flScale;
	}

	void ICModelDoc.AddDefaultMaterialGroup( string pGlobalMaterial )
	{
		materials ??= new MaterialGroup();
		materials.UseGlobalDefault = true;
		materials.GlobalDefault = string.IsNullOrEmpty( pGlobalMaterial ) ? "materials/default.vmat" : pGlobalMaterial;
	}

	ICModelDocDefaultMaterialGroup ICModelDoc.FindOrCreateDefaultMaterialGroup() => materials ??= new MaterialGroup();

	// A slot is named as the material the mesh file's own name would load: the name with .vmat.
	string ICModelDoc.GetInputMaterials()
	{
		var names = new List<string>();
		foreach ( var file in renderFiles )
		{
			if ( Read( file.FileName ) is not { } scene ) continue;
			foreach ( var surface in scene.Surfaces )
			{
				if ( surface.Indices.Length == 0 || string.IsNullOrEmpty( surface.Material ) ) continue;
				var name = surface.Material.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) ? surface.Material : surface.Material + ".vmat";
				if ( !names.Contains( name ) ) names.Add( name );
			}
		}
		return string.Join( "\n", names );
	}

	static MeshScene Read( string resourcePath )
	{
		try
		{
			var path = Path.IsPathRooted( resourcePath ) ? resourcePath : Resources.ResourceRoots.Resolve( resourcePath );
			if ( path is null || !File.Exists( path ) ) return null;
			return Path.GetExtension( path ).ToLowerInvariant() switch
			{
				".fbx" => FbxMeshLoader.ReadFile( path ),
				".obj" => ObjMeshLoader.Read( File.ReadAllText( path ) ),
				_ => null,
			};
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException )
		{
			return null;
		}
	}

	bool ICModelDoc.SaveToFile( string pFullPath )
	{
		if ( string.IsNullOrWhiteSpace( pFullPath ) ) return false;
		const string t = "\t\t\t\t\t";
		var text = new StringBuilder();
		ModelDocWriter.Begin( text );

		if ( materials is not null )
		{
			text.Append( "\t\t\t{\n\t\t\t\t_class = \"MaterialGroupList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
			text.Append( $"{t}{{\n{t}\t_class = \"DefaultMaterialGroup\"\n" );
			if ( materials.Remaps.Count == 0 ) text.Append( $"{t}\tremaps = [  ]\n" );
			else
			{
				text.Append( $"{t}\tremaps = \n{t}\t[\n" );
				foreach ( var (from, to) in materials.Remaps ) text.Append( $"{t}\t\t{{\n{t}\t\t\tfrom = {ModelDocWriter.Quote( from )}\n{t}\t\t\tto = {ModelDocWriter.Quote( to )}\n{t}\t\t}},\n" );
				text.Append( $"{t}\t]\n" );
			}
			text.Append( $"{t}\tuse_global_default = {(materials.UseGlobalDefault ? "true" : "false")}\n{t}\tglobal_default_material = {ModelDocWriter.Quote( materials.GlobalDefault )}\n{t}}},\n" );
			text.Append( "\t\t\t\t]\n\t\t\t},\n" );
		}

		if ( renderFiles.Count > 0 )
		{
			text.Append( "\t\t\t{\n\t\t\t\t_class = \"RenderMeshList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
			foreach ( var file in renderFiles )
			{
				text.Append( $"{t}{{\n{t}\t_class = \"RenderMeshFile\"\n" );
				if ( file.Name is not null ) text.Append( $"{t}\tname = {ModelDocWriter.Quote( file.Name )}\n" );
				text.Append( $"{t}\tfilename = {ModelDocWriter.Quote( file.FileName )}\n{t}\timport_translation = [ 0.0, 0.0, 0.0 ]\n{t}\timport_rotation = [ 0.0, 0.0, 0.0 ]\n{t}\timport_scale = {ModelDocWriter.Number( file.ImportScale )}\n" );
				text.Append( $"{t}\talign_origin_x_type = \"None\"\n{t}\talign_origin_y_type = \"None\"\n{t}\talign_origin_z_type = \"None\"\n{t}\tparent_bone = \"\"\n" );
				text.Append( $"{t}\timport_filter = \n{t}\t{{\n{t}\t\texclude_by_default = false\n{t}\t\texception_list = [  ]\n{t}\t}}\n{t}}},\n" );
			}
			text.Append( "\t\t\t\t]\n\t\t\t},\n" );
		}

		if ( lods.Count > 0 )
		{
			text.Append( "\t\t\t{\n\t\t\t\t_class = \"LODGroupList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
			foreach ( var (threshold, mesh) in lods ) text.Append( $"{t}{{\n{t}\t_class = \"LODGroup\"\n{t}\tswitch_threshold = {ModelDocWriter.Number( threshold )}\n{t}\tmeshes = [ {ModelDocWriter.Quote( mesh )} ]\n{t}}},\n" );
			text.Append( "\t\t\t\t]\n\t\t\t},\n" );
		}

		if ( physicsFiles.Count > 0 || hullFromRender || meshFromRender )
		{
			const string common = t + "\tparent_bone = \"\"\n" + t + "\tsurface_prop = \"default\"\n" + t + "\tcollision_tags = \"solid\"\n";
			text.Append( "\t\t\t{\n\t\t\t\t_class = \"PhysicsShapeList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
			foreach ( var file in physicsFiles ) text.Append( $"{t}{{\n{t}\t_class = \"{file.Class}\"\n{common}{t}\tfilename = {ModelDocWriter.Quote( file.FileName )}\n{t}\timport_scale = {ModelDocWriter.Number( file.ImportScale )}\n{t}}},\n" );
			if ( meshFromRender ) text.Append( $"{t}{{\n{t}\t_class = \"PhysicsMeshFromRender\"\n{common}{t}}},\n" );
			if ( hullFromRender ) text.Append( $"{t}{{\n{t}\t_class = \"PhysicsHullFromRender\"\n{common}{t}\timport_mode = \"HullPerElement\"\n{t}}},\n" );
			text.Append( "\t\t\t\t]\n\t\t\t},\n" );
		}

		if ( animations.Count > 0 )
		{
			text.Append( "\t\t\t{\n\t\t\t\t_class = \"AnimationList\"\n\t\t\t\tchildren = \n\t\t\t\t[\n" );
			foreach ( var (name, file, take) in animations )
			{
				text.Append( $"{t}{{\n{t}\t_class = \"AnimFile\"\n{t}\tname = {ModelDocWriter.Quote( name )}\n{t}\tactivity_name = \"\"\n{t}\tactivity_weight = 1\n{t}\tweight_list_name = \"\"\n{t}\tfade_in_time = 0.2\n{t}\tfade_out_time = 0.2\n" );
				text.Append( $"{t}\tlooping = false\n{t}\tdelta = false\n{t}\tworldSpace = false\n{t}\thidden = false\n{t}\tanim_markup_ordered = false\n{t}\tdisable_compression = false\n{t}\tdisable_interpolation = false\n{t}\tenable_scale = false\n" );
				text.Append( $"{t}\tsource_filename = {ModelDocWriter.Quote( file )}\n{t}\tstart_frame = -1\n{t}\tend_frame = -1\n{t}\tframerate = -1.0\n{t}\ttake = {take}\n{t}\treverse = false\n{t}}},\n" );
			}
			text.Append( "\t\t\t\t]\n\t\t\t\tdefault_root_bone_name = \"\"\n\t\t\t},\n" );
		}

		ModelDocWriter.End( text );
		return ModelDocWriter.Save( pFullPath, text );
	}

	sealed class Factory : ICModelDocStatic
	{
		ICModelDoc ICModelDocStatic.Create() => new ModelDocument();
	}

	sealed class Utils : Ig_pModelDocUtilsStatic
	{
		bool Ig_pModelDocUtilsStatic.InitFromMesh( ICModelDoc pModelDoc, string pFilename ) => pModelDoc is ModelDocument document && document.InitFromMesh( pFilename );
	}
}

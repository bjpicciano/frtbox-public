using System.Globalization;
using N = System.Numerics;
using Borealis.Source2.Models;
using Frtbox.Assets.Paths;
using Frtbox.Backend.Resources.Content;
using Frtbox.Import;
using Frtbox.Import.Meshes;
using Frtbox.Import.Native;

namespace Frtbox.Test.Resources;

[TestClass]
public class ContentTests
{
	internal static string Game
	{
		get
		{
			for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
				if ( Directory.Exists( Path.Combine( dir.FullName, "game", "core" ) ) && Directory.Exists( Path.Combine( dir.FullName, "engine" ) ) ) return Path.Combine( dir.FullName, "game" );
			Assert.Inconclusive( "no game/ folder above the test binaries" );
			return null;
		}
	}

	static void RequireAssetLib()
	{
		if ( AssetLib.TryLocate() is null ) Assert.Inconclusive( "frtbox_assetlib isn't staged (engine/Tools/NativeDeps)" );
	}

	static AssetImporter CoreImporter()
	{
		RequireAssetLib();
		return new AssetImporter( AssetRoots.FromMountOrder( [new AssetRoot( "core", Path.Combine( Game, "core" ) )] ) );
	}

	static ImportedContent Source( AssetImporter importer ) => new( () => importer, Console.WriteLine );

	[TestMethod]
	public void CoreBoxIsAModelFileWithItsDrawsAndBounds()
	{
		using var importer = CoreImporter();
		var source = Source( importer );
		var model = source.LoadModel( "models/dev/box.vmdl_c" );
		Assert.IsNotNull( model );
		Assert.IsTrue( model.Meshes.Count >= 1 && model.Meshes.All( m => m.DrawCalls.Count > 0 ), "meshes with draws" );
		var buffer = model.Meshes[0].VertexBuffers[0];
		foreach ( var semantic in new[] { "POSITION", "NORMAL", "TANGENT", "TEXCOORD" } ) Assert.IsNotNull( buffer.Find( semantic ), $"{semantic} is in the layout" );
		var draw = model.Meshes[0].DrawCalls[0];
		Assert.IsTrue( draw.IndexCount > 0 && draw.IndexCount % 3 == 0 && draw.Material.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ), $"a triangle draw with a material ({draw})" );
		Assert.IsTrue( N.Vector3.Distance( model.Maxs - model.Mins, new N.Vector3( 50 ) ) < 1, $"the dev box is 50 units ({model.Maxs - model.Mins})" );
		Assert.IsNull( source.LoadModel( "models/does_not_exist.vmdl" ), "a model that isn't there is null" );
	}

	[TestMethod]
	public void EveryCoreMaterialCompilesWithItsTextures()
	{
		var core = Path.Combine( Game, "core" );
		using var importer = CoreImporter();
		var source = Source( importer );
		var problems = new List<string>();
		int materials = 0, textures = 0;
		foreach ( var file in Directory.EnumerateFiles( Path.Combine( core, "materials" ), "*.vmat", SearchOption.AllDirectories ) )
		{
			var path = Path.GetRelativePath( core, file ).Replace( '\\', '/' );
			var material = source.LoadMaterial( path );
			if ( material is null ) { problems.Add( $"{path}: not loaded" ); continue; }
			materials++;
			if ( material.Shader == MaterialFiles.ErrorShader )
			{
				var named = Borealis.Slang.MaterialCompile.ShaderName( Borealis.Slang.VmatSource.Parse( File.ReadAllText( file ) ).Shader ) ?? "(none)";
				if ( !named.StartsWith( "shaders/error.", StringComparison.OrdinalIgnoreCase ) && File.Exists( Path.Combine( core, Borealis.Source2.Shaders.ShaderAliases.Resolve( named ) ) ) )
					problems.Add( $"{path}: {named} is there but didn't compile" );
				continue;
			}
			foreach ( var (name, texture) in material.Textures )
			{
				if ( source.LoadTexture( texture, Borealis.Source2.Materials.TextureFile.Tail ) is null ) problems.Add( $"{path}: {name} ({texture}) not loaded" );
				else textures++;
			}
		}
		Console.WriteLine( $"{materials} materials, {textures} textures" );
		Assert.IsTrue( materials > 100 && textures > 0, $"core's materials ({materials}) and textures ({textures})" );
		Assert.AreEqual( 0, problems.Count, string.Join( "\n", problems.Take( 30 ) ) );
	}

	// Two images share the texture side by side; the flip book's four frames divide its half
	[TestMethod]
	public void ATextureFilesSequencesAreItsSheet()
	{
		RequireAssetLib();
		var root = Path.Combine( Path.GetTempPath(), $"frtbox-sheet-{Guid.NewGuid():N}" );
		Directory.CreateDirectory( root );
		try
		{
			File.WriteAllBytes( Path.Combine( root, "book.tga" ), Tga( 4, 4 ) );
			File.WriteAllBytes( Path.Combine( root, "single.tga" ), Tga( 2, 2 ) );
			File.WriteAllText( Path.Combine( root, "sheet.vtex" ), """
				{ "Sequences": [
					{ "Source": "book.tga", "IsLooping": true, "FlipBook": true, "Columns": 2, "Rows": 2, "Frames": 4 },
					{ "Source": "single.tga", "IsLooping": false, "FlipBook": false, "Columns": 0, "Rows": 0, "Frames": 64 } ],
				  "OutputTypeString": "2D" }
				""" );
			File.WriteAllText( Path.Combine( root, "plain.vtex" ), """{ "Sequences": [ { "Source": "single.tga", "FlipBook": false, "Frames": 64 } ], "OutputTypeString": "2D" }""" );

			using var importer = new AssetImporter( AssetRoots.FromMountOrder( [new AssetRoot( "test", root )] ) );
			var source = Source( importer );
			var texture = source.LoadTexture( "sheet.vtex", 0 );
			Assert.IsNotNull( texture );
			Assert.AreEqual( (8, 4), (texture.Width, texture.Height), "two cells of the larger image's size" );
			var sheet = texture.Sheet;
			Assert.IsNotNull( sheet, "a sheet" );
			Assert.AreEqual( 2, sheet.Sequences.Length );
			Assert.IsFalse( sheet.Sequences[0].Clamp, "the flip book loops" );
			Assert.IsTrue( sheet.Sequences[1].Clamp );
			Assert.AreEqual( 4, sheet.Sequences[0].Frames.Length );
			Assert.AreEqual( new N.Vector4( 0.25f, 0.5f, 0.5f, 1 ), sheet.Sequences[0].Frames[3].Images[0].Uncropped, "the last frame is the book's bottom right" );
			Assert.AreEqual( new N.Vector4( 0.5f, 0, 1, 1 ), sheet.Sequences[1].Frames.Single().Images[0].Uncropped, "the second image is the right half" );
			Assert.IsNotNull( source.DescribeTexture( "sheet.vtex" )?.Sheet, "its description carries the sheet" );
			Assert.IsNull( source.LoadTexture( "plain.vtex", 0 )?.Sheet, "one image shown whole has no sheet" );
		}
		finally
		{
			Directory.Delete( root, true );
		}
	}

	static byte[] Tga( int width, int height )
	{
		var file = new byte[18 + width * height * 4];
		file[2] = 2;
		file[12] = (byte)width;
		file[14] = (byte)height;
		file[16] = 32;
		file[17] = 0x28;
		Array.Fill( file, (byte)255, 18, file.Length - 18 );
		return file;
	}

	// The file is Y-up: s&box's (x, y, z) is the file's (z, x, y)
	[TestMethod]
	public void AnFbxImportsInSboxAxes()
	{
		RequireAssetLib();
		var path = Path.Combine( Path.GetTempPath(), $"frtbox-fbx-{Guid.NewGuid():N}.fbx" );
		try
		{
			File.WriteAllText( path, BoxFbx( new N.Vector3( -1, -2, -3 ), new N.Vector3( 1, 2, 3 ) ) );
			var scene = FbxMeshLoader.ReadFile( path );
			var (min, max) = scene.Bounds().Value;
			Assert.IsTrue( N.Vector3.Distance( min, new N.Vector3( -3, -1, -2 ) ) < 1e-4f && N.Vector3.Distance( max, new N.Vector3( 3, 1, 2 ) ) < 1e-4f, $"{min}..{max}" );
			Assert.AreEqual( "Box", scene.Parts.Single().Name );
			Assert.AreEqual( 12, scene.Surfaces.Sum( s => s.TriangleCount ) );
		}
		finally
		{
			File.Delete( path );
		}
	}

	static string BoxFbx( N.Vector3 min, N.Vector3 max )
	{
		static string F( float v ) => v.ToString( "R", CultureInfo.InvariantCulture );
		(int[] Corners, N.Vector3 Normal)[] faces =
		[
			([0b000, 0b001, 0b011, 0b010], -N.Vector3.UnitX), ([0b100, 0b110, 0b111, 0b101], N.Vector3.UnitX),
			([0b000, 0b100, 0b101, 0b001], -N.Vector3.UnitY), ([0b010, 0b011, 0b111, 0b110], N.Vector3.UnitY),
			([0b000, 0b010, 0b110, 0b100], -N.Vector3.UnitZ), ([0b001, 0b101, 0b111, 0b011], N.Vector3.UnitZ),
		];
		var vertices = Enumerable.Range( 0, 8 ).SelectMany( c => new[] { ( c & 4 ) == 0 ? min.X : max.X, ( c & 2 ) == 0 ? min.Y : max.Y, ( c & 1 ) == 0 ? min.Z : max.Z } );
		var indices = faces.SelectMany( f => f.Corners.Select( ( c, i ) => i == 3 ? -c - 1 : c ) );
		var normals = faces.SelectMany( f => Enumerable.Repeat( new[] { f.Normal.X, f.Normal.Y, f.Normal.Z }, 4 ).SelectMany( n => n ) );
		return $$"""
			; FBX 7.4.0 project file
			FBXHeaderExtension:  {
				FBXHeaderVersion: 1003
				FBXVersion: 7400
			}
			GlobalSettings:  {
				Version: 1000
				Properties70:  {
					P: "UpAxis", "int", "Integer", "",1
					P: "UpAxisSign", "int", "Integer", "",1
					P: "FrontAxis", "int", "Integer", "",2
					P: "FrontAxisSign", "int", "Integer", "",1
					P: "CoordAxis", "int", "Integer", "",0
					P: "CoordAxisSign", "int", "Integer", "",1
					P: "UnitScaleFactor", "double", "Number", "",1
				}
			}
			Objects:  {
				Geometry: 1000, "Geometry::Box", "Mesh" {
					Vertices: *24 {
						a: {{string.Join( ",", vertices.Select( F ) )}}
					}
					PolygonVertexIndex: *24 {
						a: {{string.Join( ",", indices )}}
					}
					GeometryVersion: 124
					LayerElementNormal: 0 {
						Version: 101
						Name: ""
						MappingInformationType: "ByPolygonVertex"
						ReferenceInformationType: "Direct"
						Normals: *72 {
							a: {{string.Join( ",", normals.Select( F ) )}}
						}
					}
					Layer: 0 {
						Version: 100
						LayerElement:  {
							Type: "LayerElementNormal"
							TypedIndex: 0
						}
					}
				}
				Model: 1001, "Model::Box", "Mesh" {
					Version: 232
				}
			}
			Connections:  {
				C: "OO",1000,1001
				C: "OO",1001,0
			}
			""";
	}
}

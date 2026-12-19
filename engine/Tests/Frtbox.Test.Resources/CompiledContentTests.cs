using System.Diagnostics;
using System.Reflection;
using Borealis.Backend.Upscalers;
using Borealis.Content;
using Borealis.Shaders;
using Borealis.Slang;
using Borealis.Source2;
using Borealis.Source2.Materials;
using Borealis.Source2.Models;
using Frtbox.Assets.Paths;

namespace Frtbox.Test.Resources;

[TestClass, TestCategory( "HardRule" )]
public class CompiledContentTests
{
	[TestMethod]
	public void CompiledReferencesResolveToTheirSource()
	{
		var root = Directory.CreateTempSubdirectory( "frtbox-roots-" ).FullName;
		try
		{
			Directory.CreateDirectory( Path.Combine( root, "models" ) );
			File.WriteAllText( Path.Combine( root, "models", "box.vmdl" ), "" );
			File.WriteAllText( Path.Combine( root, "models", "box.vmdl_c" ), "" );
			File.WriteAllText( Path.Combine( root, "models", "compiled.vmdl_c" ), "" );

			var roots = AssetRoots.FromMountOrder( [new AssetRoot( "project", root )] );
			Assert.AreEqual( Path.Combine( root, "models", "box.vmdl" ), roots.Resolve( "models/box.vmdl_c" ).FullPath );
			Assert.AreEqual( AssetResolutionStatus.Missing, roots.Resolve( "models/compiled.vmdl" ).Status, "a compiled file without its source is nothing" );
			Assert.AreEqual( AssetResolutionStatus.Missing, roots.Resolve( "models/compiled.vmdl_c_c" ).Status );
			Assert.IsFalse( roots.Files( roots.SearchOrder[0] ).Any( x => x.EndsWith( "_c", StringComparison.Ordinal ) ) );
		}
		finally
		{
			Directory.Delete( root, true );
		}
	}

	[TestMethod]
	public void FindsNoCompiledContentBesideItsSource()
	{
		var root = Directory.CreateTempSubdirectory( "frtbox-contentfiles-" ).FullName;
		try
		{
			string[] sources = ["models/box.vmdl", "materials/box.vmat", "materials/box.vtex", "maps/box.vmap", "maps/box/world.vwrld", "shaders/box.shader"];
			foreach ( var source in sources )
			{
				var full = Path.Combine( root, source );
				Directory.CreateDirectory( Path.GetDirectoryName( full ) );
				File.WriteAllText( full, "source" );
				File.WriteAllText( full + "_c", "garbage" );
			}

			var asked = new List<string>();
			var files = new ContentFiles( root ) { Resolve = path => { asked.Add( path ); return null; } };
			foreach ( var source in sources )
			{
				Assert.AreEqual( Path.Combine( root, source ), files.FindSource( source ), source );
				var compiled = files.Find( source, out _ );
				if ( source.EndsWith( ".shader" ) ) Assert.AreEqual( Path.Combine( root, source + "_c" ), compiled );
				else
				{
					Assert.IsNull( compiled, source );
					Assert.IsNull( files.Find( source + "_c", out _ ), $"{source}_c" );
				}
			}

			Assert.IsNull( files.Find( "shaders/elsewhere.shader", out _ ) );
			CollectionAssert.AreEqual( new[] { "shaders/elsewhere.shader_c" }, asked, "the host is asked for a shader's compile only" );
		}
		finally
		{
			Directory.Delete( root, true );
		}
	}

	[TestMethod]
	public void HoldsNoReaderOfCompiledFiles()
	{
		string[] readers = ["Kv3", "ResourceFile", "VpkFile", "ZstdDictionary", "Zstd", "Lz4", "TextureHeader", "EntityLump", "SoundResource", "ByteReader", "Meshopt", "Source2ShaderReader", "TextureSheetReader"];
		foreach ( var assembly in new[] { typeof( ContentFiles ).Assembly, typeof( TextureFile ).Assembly, typeof( ShaderFile ).Assembly } )
		{
			var names = assembly.GetTypes().Select( t => t.Name ).ToHashSet();
			foreach ( var reader in readers ) Assert.IsFalse( names.Contains( reader ), $"{reader} is in {assembly.GetName().Name}" );
			Assert.AreEqual( 0, assembly.GetManifestResourceNames().Length, assembly.GetName().Name );
		}

		foreach ( var type in new[] { typeof( ShaderFile ), typeof( MaterialFile ), typeof( TextureFile ), typeof( ModelFile ), typeof( MorphSet ), typeof( Borealis.Source2.World.WorldFile ) } )
		{
			var entries = type.GetMethods( BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static )
				.Where( m => m.Name.StartsWith( "Read", StringComparison.Ordinal ) || m.Name.StartsWith( "Load", StringComparison.Ordinal ) )
				.Select( m => m.Name ).ToList();
			Assert.AreEqual( 0, entries.Count, $"{type.Name} reads: {string.Join( ", ", entries )}" );
		}
	}

	[TestMethod, Timeout( 600_000 )]
	public void AProjectShaderLeavesACompiledFileBesideItAlone()
	{
		var core = ContentFiles.FindGame().Roots.FirstOrDefault( r => File.Exists( Path.Combine( r, "shaders", "sbox", "pass.slangh" ) ) );
		Assert.IsNotNull( core, "no core shaders: build first" );
		var native = Path.Combine( Path.GetDirectoryName( core ), "bin", OperatingSystem.IsWindows() ? "win64" : "linuxsteamrt64" );
		if ( OperatingSystem.IsWindows() ) SetDllDirectoryW( native );

		var root = Directory.CreateTempSubdirectory( "frtbox-foreign-compiled-" ).FullName;
		var folder = SlangOutput.Folder;
		try
		{
			var shaders = Path.Combine( root, "Assets", "shaders" );
			Directory.CreateDirectory( shaders );
			var path = Path.Combine( shaders, "foreign.shader" );
			File.WriteAllText( path, "import sbox.surface.v1;\n\npublic struct Foreign : ISurface\n{\n\tpublic void Evaluate( SurfaceInput i, inout SurfaceOutput o )\n\t{\n\t\to.Albedo = float3( 1, 1, 1 );\n\t\to.Opacity = 1;\n\t\to.Roughness = 0.5;\n\t}\n}\n" );

			var beside = path + SlangOutput.Suffix;
			byte[] foreign = [.. "VFX\0"u8.ToArray(), .. Enumerable.Range( 0, 4096 ).Select( i => (byte)(i * 31) )];
			File.WriteAllBytes( beside, foreign );
			var written = File.GetLastWriteTimeUtc( beside );

			SlangOutput.Folder = Path.Combine( root, "shadercache" );
			var compiled = SlangOutput.PathOf( path );
			Assert.AreNotEqual( beside, compiled );

			var log = new List<string>();
			var compiler = new SlangCompiler( native, [shaders, Path.Combine( core, "shaders" )] ) { CacheFolder = Path.Combine( root, "cache" ), UseOffline = false };
			Assert.AreEqual( OfflineResult.Compiled, compiler.CompileCacheAsync( path, compiled, log: log.Add ).GetAwaiter().GetResult(), string.Join( "\n", log ) );
			Assert.IsTrue( ShaderFormat.IsSlangCompiledFile( compiled ), "compiled into the folder" );

			CollectionAssert.AreEqual( foreign, File.ReadAllBytes( beside ), "the compiled file's bytes are unchanged" );
			Assert.AreEqual( written, File.GetLastWriteTimeUtc( beside ), "nor was it written" );
		}
		finally
		{
			SlangOutput.Folder = folder;
			try { Directory.Delete( root, true ); } catch ( IOException ) { }
		}
	}

	[System.Runtime.InteropServices.DllImport( "kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true )]
	static extern bool SetDllDirectoryW( string path );

	// Upstream loads these from beside the engine when present, as an s&box install has them
	[TestMethod]
	public void ClosedLibrariesAreNeverLoaded()
	{
		if ( !OperatingSystem.IsWindows() ) Assert.Inconclusive( $"{HardRuleSkip.NotWindows}: planted as Windows libraries and read back from the loaded modules" );

		var folder = Directory.CreateTempSubdirectory( "frtbox-closed-libraries-" ).FullName;
		try
		{
			var system = Path.Combine( Environment.SystemDirectory, "version.dll" );
			var planted = new[] { "spirv_optimizer.dll", "borealis_upscalers.dll" }.Select( x => Path.Combine( folder, x ) ).ToList();
			foreach ( var path in planted ) File.Copy( system, path );

			var optimizer = typeof( SlangOutput ).Assembly.GetType( "Borealis.Slang.SpirvOptimizer", throwOnError: true );
			Assert.IsFalse( (bool)optimizer.GetMethod( "Available" ).Invoke( null, [folder] ), "the shader compiler would optimize through spirv_optimizer" );

			var directory = TemporalUpscaler.Directory;
			TemporalUpscaler.Directory = folder;
			try { Assert.IsFalse( TemporalUpscaler.Available, "an upscaler would run through borealis_upscalers" ); }
			finally { TemporalUpscaler.Directory = directory; }

			using var process = Process.GetCurrentProcess();
			var loaded = process.Modules.Cast<ProcessModule>().Select( x => x.FileName ).Where( x => planted.Contains( x, StringComparer.OrdinalIgnoreCase ) ).ToList();
			Assert.AreEqual( 0, loaded.Count, $"loaded: {string.Join( ", ", loaded )}" );
		}
		finally
		{
			try { Directory.Delete( folder, true ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
		}
	}
}

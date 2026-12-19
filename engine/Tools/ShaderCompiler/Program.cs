using System;
using System.Linq;

namespace Facepunch.ShaderCompiler;

public static partial class Program
{
	[STAThread]
	public static int Main( string[] args )
	{
		// Every surface, raw module and pass module (each .shader; a VFX one as the module it converts to) under the shaders
		// folders compiled offline into game/shadercache (Borealis.Backend.OfflineShaders.FillCaches), only those whose inputs
		// changed; nothing is written beside a source. Needs no engine
		// With --dump-spirv folder, every surface's and pass module's stages written as SPIR-V for SboxBuild shader-stats into
		// that folder and nothing else written (the shaders among the files named after it, when there are any)
		// With -validate-uniformity, Slang's uniformity check runs too (a diagnostic: it changes no code), its findings told as warnings
		var game = System.IO.Directory.GetCurrentDirectory();
		Borealis.Backend.OfflineShaders.UseNativeFolder( game );
		if ( args.Any( x => x.Equals( "-slang", StringComparison.OrdinalIgnoreCase ) ) )
		{
			Borealis.Backend.OfflineShaders.ValidateUniformity = args.Any( x => x.Equals( "-validate-uniformity", StringComparison.OrdinalIgnoreCase ) );
			// -assets folder: a mount's or addon's own shaders (every .shader under it) compiled beside themselves, as a game
			// project's are, instead of the engine's
			var assets = Array.IndexOf( args, "-assets" );
			if ( assets >= 0 && assets + 1 < args.Length )
			{
				var folder = System.IO.Path.GetFullPath( args[assets + 1] );
				if ( !System.IO.Directory.Exists( folder ) )
				{
					Console.Error.WriteLine( $"Assets folder not found: {folder}" );
					return 1;
				}

				return Borealis.Backend.OfflineShaders.CompileGameShadersAsync( game, folder, Console.WriteLine, Environment.ProcessorCount ).GetAwaiter().GetResult() == 0 ? 0 : 1;
			}

			var dump = Array.IndexOf( args, "--dump-spirv" );
			if ( dump >= 0 && dump + 1 < args.Length )
			{
				var only = args.Skip( dump + 2 ).Where( x => !x.StartsWith( '-' ) ).ToArray();
				return Borealis.Backend.OfflineShaders.DumpSurfaces( game, System.IO.Path.GetFullPath( args[dump + 1] ), only, Console.WriteLine ) == 0 ? 0 : 1;
			}

			// -cache (what f&rtbox's build names; the default) -store <folder>: offline compiles shared by every checkout on the
			// machine (the build passes the shared dependency cache's)
			var store = Array.IndexOf( args, "-store" );
			var storeFolder = store >= 0 && store + 1 < args.Length ? System.IO.Path.GetFullPath( args[store + 1] ) : null;
			return Borealis.Backend.OfflineShaders.FillCaches( game, Console.WriteLine, storeFolder ) == 0 ? 0 : 1;
		}

		// The record definitions (core/shaders/sbox/records.slangh): the C# structs and HLSL offsets they make, where stale
		if ( args.Any( x => x.Equals( "-records", StringComparison.OrdinalIgnoreCase ) ) )
			return Borealis.Backend.OfflineShaders.UpdateRecords( game, Console.WriteLine );

		Console.Error.WriteLine( "Usage: ShaderCompiler -slang [-validate-uniformity] [-assets <folder>] [-cache [-store <folder>]] [--dump-spirv <folder> [shaders...]] | -records" );
		return 1;
	}
}

using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Borealis.Source2;
using Borealis.Slang;

namespace Borealis.Backend;

public static partial class OfflineShaders
{
	/// <summary>Where offline Slang compiles are kept; an export carries it.</summary>
	public static string CacheFolderIn( string game ) => Path.Combine( game, "shadercache" );

	/// <summary>Compiles the engine's Slang shaders offline; returns how many failed.</summary>
	public static int FillCaches( string game, Action<string> log, string store = null )
	{
		var clock = Stopwatch.StartNew();
		var shaders = Path.Combine( game, "core", "shaders" );
		if ( !File.Exists( Path.Combine( shaders, "sbox", "surface.slang" ) ) )
		{
			log?.Invoke( $"No Slang surface library in {shaders}" );
			return 1;
		}

		var folder = CacheFolderIn( game );
		Directory.CreateDirectory( folder );
		SlangOutput.Folder = folder;
		SlangCompiler.CompileThreads = Environment.ProcessorCount;
		if ( UpdateRecords( game, log ) != 0 ) return 1;

		var sources = Sources( game, log );
		var compiler = new SlangCompiler( EngineFolders.NativeIn( game ), [shaders] ) { CacheFolder = Path.Combine( game, ".source2", "borealisoffline" ), UseOffline = false, Warning = log, ValidateUniformity = ValidateUniformity };
		var outputs = sources.Select( s => Path.GetFullPath( s.Output ?? SlangOutput.PathOf( s.Source ) ) ).ToList();
		var seeded = 0;
		var results = Task.WhenAll( sources.Select( ( s, i ) => Task.Run( async () =>
		{
			if ( store is not null && !compiler.OfflineCurrent( s.Source, outputs[i] ) && SharedShaderStore.Seed( store, outputs[i], () => compiler.OfflineCurrent( s.Source, outputs[i] ) ) )
				Interlocked.Increment( ref seeded );
			var result = await compiler.CompileOfflineAsync( s.Source, outputs[i], log ).ConfigureAwait( false );
			if ( result is OfflineResult.Compiled or OfflineResult.Failed ) log?.Invoke( $"{Path.GetFileName( s.Source )}: {result}" );
			return result;
		} ) ) ).GetAwaiter().GetResult();

		var current = outputs.ToHashSet( StringComparer.OrdinalIgnoreCase );
		var names = sources.Select( s => Path.GetFileName( s.Source ) + "." ).ToList();
		var removed = 0;
		foreach ( var file in Directory.EnumerateFiles( folder, "*.slangout" ) )
		{
			var name = Path.GetFileName( file );
			if ( current.Contains( Path.GetFullPath( file ) ) || !names.Any( n => name.StartsWith( n, StringComparison.OrdinalIgnoreCase ) ) ) continue;
			try
			{
				File.Delete( file );
				removed++;
			}
			catch ( IOException ) { }
		}

		// For a copy of the game without Slang (an export) to judge them by
		SlangOutput.RecordCompiler( EngineFolders.NativeIn( game ) );

		var added = 0;
		if ( store is not null )
		{
			for ( int i = 0; i < sources.Count; i++ )
			{
				if ( results[i] is OfflineResult.Compiled or OfflineResult.UpToDate && File.Exists( outputs[i] ) && SharedShaderStore.Add( store, outputs[i] ) ) added++;
			}
			SharedShaderStore.Prune( store );
		}

		var failed = results.Count( r => r == OfflineResult.Failed );
		var shared = store is null ? "" : $", {seeded} from the shared store, {added} added to it";
		log?.Invoke( $"Slang caches: {results.Count( r => r == OfflineResult.Compiled )} compiled, {results.Count( r => r == OfflineResult.UpToDate )} up to date{shared}, {failed} failed, {results.Count( r => r == OfflineResult.Skipped )} not shaders, {removed} old removed, in {clock.Elapsed.TotalSeconds:F0} s" );
		return failed;
	}

	/// <summary>Engine shaders whose offline compile isn't current for the given Slang.</summary>
	public static List<string> StaleCaches( string game, string slangDirectory )
	{
		var shaders = Path.Combine( game, "core", "shaders" );
		var previous = SlangOutput.Folder;
		SlangOutput.Folder = CacheFolderIn( game );
		try
		{
			var compiler = new SlangCompiler( slangDirectory, [shaders] );
			return [.. Sources( game, null ).Where( s => !compiler.OfflineCurrent( s.Source, s.Output ) ).Select( s => s.Source )];
		}
		finally
		{
			SlangOutput.Folder = previous;
		}
	}

	/// <summary>Slang loads spirv-opt and slang-glslang by name, so the native folder must be on the DLL search path.</summary>
	public static void UseNativeFolder( string game )
	{
		if ( OperatingSystem.IsWindows() ) SetDllDirectoryW( EngineFolders.NativeIn( game ) );
	}

	[DllImport( "kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true )]
	static extern bool SetDllDirectoryW( string path );
}

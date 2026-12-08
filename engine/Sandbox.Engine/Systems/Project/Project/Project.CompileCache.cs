using System.Diagnostics;
using System.IO;

namespace Sandbox;

public partial class Project
{
	bool OwnCompileCacheApplies => !IsBuiltIn && Config?.Type is "game" or "library" && !Application.IsUnitTest && !DisableAssemblyCache;

	// A folder per kind of process, whose compiles differ, so a server and a client of one project don't replace each other's
	internal string OwnCompileCacheFolder => Path.Combine( GetRootPath(), ".sbox", "frtbox", "bin", OwnCompileProcess );

	static string OwnCompileProcess => Application.IsDedicatedServer ? "server" : Application.IsEditor ? "editor" : Application.IsStandalone ? "standalone" : "client";

	readonly Dictionary<string, Dictionary<string, string>> ownCompileInputs = new();

	internal static readonly Lazy<string> EngineAssemblyIds = new( () => CompileCache.EngineAssemblies( EngineFileSystem.Root.GetFullPath( "bin/managed" ) ) );

	static readonly HashSet<string> ShaderFiles = new( [".slang", ".slangh", ".hlsl", ".shader", ".fxc"], StringComparer.OrdinalIgnoreCase );

	static readonly Lazy<string> EngineShaders = new( () =>
	{
		var slang = Directory.Exists( EngineFileSystem.Root.GetFullPath( "bin" ) ) ? Directory.EnumerateFiles( EngineFileSystem.Root.GetFullPath( "bin" ), "slang*.dll", SearchOption.AllDirectories )
			.Select( f => $"{Path.GetFileName( f )}|{new FileInfo( f ).Length}|{FileVersionInfo.GetVersionInfo( f ).FileVersion}" ).Order( StringComparer.Ordinal ) : Enumerable.Empty<string>();
		return CompileCache.Of( $"{Borealis.Slang.SlangCompiler.Version}\n{string.Join( "\n", slang )}\n{CompileCache.Contents( [EngineFileSystem.Root.GetFullPath( "core/shaders" )] )}" );
	} );

	Dictionary<string, string> OwnProjectInputs()
	{
		var inputs = OwnSourceInputs();
		inputs["engine"] = EngineAssemblyIds.Value;
		inputs["compiler"] = CompileCache.Of( $"{typeof( Microsoft.CodeAnalysis.CSharp.CSharpCompilation ).Assembly.ManifestModule.ModuleVersionId}|{typeof( Compiler ).Assembly.ManifestModule.ModuleVersionId}" );
		inputs["process"] = $"server={Application.IsDedicatedServer} editor={Application.IsEditor} standalone={Application.IsStandalone}";
		inputs["shaders"] = CompileCache.Of( $"{EngineShaders.Value}|{inputs["shaders"]}" );

		// A library's own key leaves other libraries out: which are active when it's taken depends on the order they mount in, so it never matched.
		if ( Config.Type is "game" or "addon" or "mount" )
		{
			foreach ( var library in Libraries.Where( x => x != this ) )
				inputs[$"library {library.Config.FullIdent}"] = LibraryInput( library );
		}
		return inputs;
	}

	// Shaders count: the typed surface classes are generated from them
	internal Dictionary<string, string> OwnSourceInputs() => new()
	{
		["settings"] = CompileCache.Of( $"{Config.FullIdent}|{Config.Type}|{Config.IsStandaloneOnly}|{Json.SerializeAsObject( Config.GetCompileSettings() ).ToJsonString()}" ),
		["packages"] = CompileCache.Of( string.Join( ";", PackageReferences().Concat( EditorPackageReferences() ).Select( x => x.FullIdent ).Order( StringComparer.Ordinal ) ) ),
		["code"] = CompileCache.Contents( [HasCodePath() ? GetCodePath() : null] ),
		["editor code"] = CompileCache.Contents( [HasEditorPath() ? GetEditorPath() : null] ),
		["shaders"] = CompileCache.Contents( [HasAssetsPath() ? GetAssetsPath() : null], f => ShaderFiles.Contains( Path.GetExtension( f ) ) ),
	};

	internal static string LibraryInput( Project library ) => CompileCache.Key( library.OwnSourceInputs() );

	static Dictionary<string, string> WithCompiler( Dictionary<string, string> project, Compiler compiler ) => new( project )
	{
		["assembly"] = compiler.AssemblyName,
		["configuration"] = CompileCache.Of( Json.Serialize( compiler.GetConfiguration() ) ),
		["generated"] = CompileCache.Of( compiler.GeneratedCode.ToString() ),
	};

	// A miss is told when the compile starts: compilers are set up again once libraries mount, and only the last set-up counts
	void LoadOwnCompiles()
	{
		ownCompileMiss = null;

		// An export's game has no code to compile, only its shipped assemblies: its key would load Roslyn and hash every engine assembly and shader for nothing
		if ( !HasCompiler ) return;

		if ( !CompileCache.Enabled )
		{
			ownCompileMiss = "the cache is off: FRTBOX_COMPILE_CACHE=0";
			return;
		}

		var clock = Stopwatch.StartNew();
		var project = OwnProjectInputs();
		var used = new List<string>();
		var compiling = new List<string>();
		foreach ( var compiler in new[] { Compiler, EditorCompiler } )
		{
			if ( compiler is null ) continue;
			if ( !CompileCache.TryLoad( OwnCompileCacheFolder, compiler.AssemblyName, WithCompiler( project, compiler ), out var dll, out var cll, out var reason ) )
			{
				compiling.Add( $"{compiler.AssemblyName}: {reason}" );
				continue;
			}

			compiler.UpdateFromCachedAssembly( dll );

			// As a compile leaves it, for a dedicated server alone: it publishes this archive with its SERVER define stripped, and without it would send the kept one, define and all
			// Its configuration as well: Whitelist isn't serialized, so the kept one would claim the access check ran. Other processes never read it, and parsing it costs a large game's start most of a second
			if ( cll is not null && Application.IsDedicatedServer ) compiler.Output.Archive = new CodeArchive( cll ) { Configuration = compiler.GetConfiguration() };
			AssemblyFileSystem.CreateDirectory( "/.bin" );
			AssemblyFileSystem.WriteAllBytes( $"/.bin/{compiler.AssemblyName}.dll", dll );
			if ( cll is not null ) AssemblyFileSystem.WriteAllBytes( $"/.bin/{compiler.AssemblyName}.cll", cll );
			if ( compiler.BuildSuccess ) compiler.Group.ClearForRecompile( compiler );
			used.Add( compiler.AssemblyName );
			if ( Application.IsEditor && cll is not null )
			{
				cachedToPrime[compiler] = cll;
				primeAfter = Environment.TickCount64 + PrimeDelay;
			}
		}

		if ( compiling.Count > 0 ) ownCompileMiss = $"{(used.Count > 0 ? $"{string.Join( ", ", used )} from the cache; " : "")}{string.Join( "; ", compiling )}";
		else if ( used.Count > 0 ) Log.Info( $"compile cache: {Config.FullIdent}: code from the cache [{clock.ElapsedMilliseconds} ms]" );
	}

	// The editor's first edit after a cached start compiles everything and can't fast hotload, unless each cached compiler is primed (CompileGroup.PrimeAsync). Once the start has settled, as it competes for the CPU
	static readonly Dictionary<Compiler, byte[]> cachedToPrime = new();
	static long primeAfter;
	const long PrimeDelay = 5000;

	internal static void PrimeCachedCompiles()
	{
		if ( cachedToPrime.Count == 0 || Environment.TickCount64 < primeAfter || LoadingScreen.IsVisible ) return;
		if ( CompileGroup is not { } group || group.IsBuilding || group.NeedsBuild ) return;

		var cached = cachedToPrime.Select( x => (x.Key, x.Value) ).ToList();
		cachedToPrime.Clear();
		_ = group.PrimeAsync( cached );
	}

	// For the editor's package loader after a build: cached code otherwise reaches it only through the folder watcher, too late (an editor assembly then loaded without its cached game).
	internal static List<CompilerOutput> CurrentOutputs()
		=> All.SelectMany( x => new[] { x.Compiler, x.EditorCompiler } ).Where( x => x is { BuildSuccess: true } ).Select( x => x.Output ).ToList();

	string ownCompileMiss;

	void TakeOwnCompileInputs()
	{
		if ( ownCompileMiss is not null ) Log.Info( $"compile cache: {Config.FullIdent}: compiling ({ownCompileMiss})" );
		ownCompileMiss = null;
		ownCompileInputs.Clear();
		if ( !CompileCache.Enabled || !HasCompiler ) return;
		var project = OwnProjectInputs();
		foreach ( var compiler in new[] { Compiler, EditorCompiler } )
			if ( compiler is not null ) ownCompileInputs[compiler.AssemblyName] = WithCompiler( project, compiler );
	}

	void SaveOwnCompile( Compiler compiler, byte[] dll, byte[] cll )
	{
		if ( !CompileCache.Enabled || !ownCompileInputs.TryGetValue( compiler.AssemblyName, out var inputs ) ) return;
		try { CompileCache.Save( OwnCompileCacheFolder, compiler.AssemblyName, inputs, dll, cll ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { Log.Warning( $"compile cache: couldn't keep {compiler.AssemblyName}: {e.Message}" ); }
	}
}

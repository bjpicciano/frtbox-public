using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;

namespace Sandbox;

// A joining client compiles the host's code archives; the same archive against the same references compiles to the same assembly, so it is kept and the next join skips the compile.
// The code-access check runs inside the compile that made the entry, and the archive's configuration and the compiler are both in the key.
internal static class NetworkCompileCache
{
	static string Folder => EngineFileSystem.Root.GetFullPath( "/.source2/cache/frtbox/network-code" );

	static readonly Lazy<string> CompilerIdentity = new( () => CompileCache.Of( $"{typeof( Microsoft.CodeAnalysis.CSharp.CSharpCompilation ).Assembly.ManifestModule.ModuleVersionId}|{typeof( Compiler ).Assembly.ManifestModule.ModuleVersionId}" ) );

	static readonly ConditionalWeakTable<Compiler, Dictionary<string, string>> missed = new();

	internal static void Attach( Compiler compiler, byte[] archive )
	{
		if ( !CompileCache.Enabled ) return;
		var digest = Convert.ToHexString( SHA256.HashData( archive ) );
		compiler.LoadCachedAssembly = ( _, references ) => Load( compiler, digest, references );
	}

	static byte[] Load( Compiler compiler, string archive, IReadOnlyList<PortableExecutableReference> references )
	{
		var inputs = new Dictionary<string, string>
		{
			["archive"] = archive,
			["references"] = CompileCache.Of( string.Join( "\n", references.Select( Identity ).Order( StringComparer.Ordinal ) ) ),
			["compiler"] = CompilerIdentity.Value,
			// The source generators and the code upgrader shape the output too, and no game references them
			["engine"] = Project.EngineAssemblyIds.Value,
			["process"] = $"server={Application.IsDedicatedServer} editor={Application.IsEditor} standalone={Application.IsStandalone}",
		};

		if ( CompileCache.TryLoad( Folder, compiler.AssemblyName, inputs, out var dll, out _, out var reason ) )
		{
			Log.Info( $"compile cache: {compiler.AssemblyName} from the host, from the cache" );
			return dll;
		}

		Log.Info( $"compile cache: {compiler.AssemblyName} from the host: compiling ({reason})" );
		missed.AddOrUpdate( compiler, inputs );
		return null;
	}

	// Its module id changes with every build of the assembly it names
	static string Identity( PortableExecutableReference reference )
	{
		try
		{
			if ( reference.GetMetadata() is Microsoft.CodeAnalysis.AssemblyMetadata assembly )
				return $"{reference.Display}|{assembly.GetModules()[0].GetModuleVersionId():N}";
			if ( reference.GetMetadata() is ModuleMetadata module )
				return $"{reference.Display}|{module.GetModuleVersionId():N}";
		}
		catch ( Exception e ) when ( e is BadImageFormatException or IOException ) { }

		return $"{reference.Display}|unreadable";
	}

	// After every build, failed or not: what it missed is only true of it, and a later build of the same compiler (a dependent's rebuild) never asks the cache again
	internal static void Keep( IEnumerable<CompilerOutput> outputs )
	{
		var kept = outputs.Where( x => x is { Successful: true, AssemblyData: not null } && missed.TryGetValue( x.Compiler, out _ ) ).Select( x => (Output: x, Inputs: missed.TryGetValue( x.Compiler, out var inputs ) ? inputs : null) ).ToList();
		missed.Clear();
		foreach ( var (output, inputs) in kept )
		{
			var dll = output.AssemblyData;
			try { CompileCache.Save( Folder, output.Compiler.AssemblyName, inputs, dll, null ); }
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { Log.Warning( $"compile cache: couldn't keep {output.Compiler.AssemblyName}: {e.Message}" ); }
		}
	}
}

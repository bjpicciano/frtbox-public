using System.IO;

namespace Borealis.Slang;

public sealed partial class SlangCompiler
{
	/// <summary>What an offline compile of <paramref name="declaration"/> is made from, as its file records it (<see cref="SlangOutput.Current"/>).</summary>
	string OfflineIdentity( ShaderDeclaration declaration, string checking, string vertexVariants ) =>
		$"{CompileCache.Identity( slangDirectory )}|{(declaration.Kind == ShaderModuleKind.Pass ? PassStages : declaration.Kind == ShaderModuleKind.Raw ? "raw" : SurfaceStages)}{checking}{vertexVariants}{ShaderDeclaration.CacheSalt( declaration )}";

	/// <summary>
	/// Whether the offline compile of <paramref name="source"/> (<paramref name="output"/>, else where
	/// <see cref="SlangOutput.PathOf"/> finds it) is current for this compiler, so a game reads it and compiles nothing; true
	/// for a file that isn't a shader module. Reads only: nothing is compiled or written.
	/// </summary>
	public bool OfflineCurrent( string source, string output = null )
	{
		source = Path.GetFullPath( source );
		string text;
		try
		{
			text = ShaderFormat.ModuleText( source, File.ReadAllText( source ) );
		}
		catch ( ShaderCompileException )
		{
			return false;
		}

		var declaration = ShaderDeclaration.Parse( text );
		if ( declaration.Kind == ShaderModuleKind.None ) return true;
		// As CompileOffline accepts one: a checked compile serves an unchecked build
		string[] accepted = Validates( source ) ? [OfflineIdentity( declaration, "|checked", "" )] : [OfflineIdentity( declaration, "", "" ), OfflineIdentity( declaration, "|checked", "" ), OfflineIdentity( declaration, "|unchecked", "" )];
		var paths = Paths( source );
		return SlangOutput.At( output ?? SlangOutput.PathOf( source ) ) is { } existing && accepted.Any( a => existing.Current( a, text, paths ) );
	}

	/// <summary>
	/// The <c>[Material]</c> struct of a surface's <paramref name="declaration"/> as its compiled record or the cache
	/// keeps it, never compiling (where no Slang is installed: an export); null when neither has it.
	/// </summary>
	internal MaterialLayout RecordedLayout( string path, ShaderDeclaration declaration )
	{
		path = Path.GetFullPath( path );
		var tier = declaration.Kind == ShaderModuleKind.Raw ? ShaderTier.Raw : ShaderTier.Surface;
		return CompileCache.Load( CacheFolder, Offline( path ), Paths( path ), slangDirectory, tier, path, declaration.Text, layout: true, declaration: declaration )?.Material;
	}
}

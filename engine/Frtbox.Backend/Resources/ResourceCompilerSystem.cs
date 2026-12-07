using System;
using System.IO;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Resources;

// Nothing is ever compiled to a _c file (hard rule): a source is already what a load reads, so compiling one succeeds at once and writes nothing
internal sealed class ResourceCompilerSystem : IIResourceCompilerSystemStatic
{
	static bool SourceExists( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return false;
		if ( path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) path = path[..^2];
		try
		{
			if ( Path.IsPathFullyQualified( path ) ) return File.Exists( path );
		}
		catch ( ArgumentException ) { return false; }
		return ResourceRoots.Resolve( path ) is not null;
	}

	// The data given is the resource's source; there is no compiled form to make of it. A tool's generated resource in the editor's temporary folder (Shader Graph's texture definitions) is written there for a load to read. Anywhere else nothing is written: native wrote the compiled file and left the source as it was, so a project's own source is never replaced.
	unsafe bool IIResourceCompilerSystemStatic.GenerateResourceFile( string path, IntPtr pData, int size ) => Write( path, new ReadOnlySpan<byte>( (void*)pData, Math.Max( size, 0 ) ) );

	bool IIResourceCompilerSystemStatic.GenerateResourceFile( string path, string text ) => Write( path, System.Text.Encoding.UTF8.GetBytes( text ?? "" ) );

	static bool Write( string path, ReadOnlySpan<byte> data )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return false;
		try
		{
			if ( !Path.IsPathFullyQualified( path ) || path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) || data.IsEmpty || !ResourceRoots.InEditorTemporary( path ) ) return true;
			path = Path.GetFullPath( path );
			if ( File.Exists( path ) && data.SequenceEqual( File.ReadAllBytes( path ) ) ) return true;
			Directory.CreateDirectory( Path.GetDirectoryName( path )! );
			File.WriteAllBytes( path, data );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException )
		{
			Runtime.Log( $"resources: {path}: {e.Message}" );
			return false;
		}

		ResourceRoots.FilesChanged();
		return true;
	}

	bool IIResourceCompilerSystemStatic.GenerateResourceFileForced( string path, string text ) => !string.IsNullOrWhiteSpace( path );

	bool IIResourceCompilerSystemStatic.CompileFile( string path ) => SourceExists( path );

	void IIResourceCompilerSystemStatic.MountBuildJobStaging( string staging, bool mount ) { }

	void IIResourceCompilerSystemStatic.UnloadBuildJobs() { }

	bool IIResourceCompilerSystemStatic.HasLoadedCompiledFile( string fullPath ) => false;

	void IIResourceCompilerSystemStatic.RunMainThreadWork() { }
}

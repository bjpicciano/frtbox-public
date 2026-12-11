using Sandbox.Engine;

namespace Sandbox;

public partial class ResourceSystem
{
	// Compiled names are aliases of their sources except for types that have no compiled form (BaseFileSystem.ReadPath)
	static ResourceSystem()
	{
		BaseFileSystem.IsUncompiledType = extension => GlobalContext.Current is { TypeLibrary: not null, ResourceSystem: { } resources } && resources.TryGetType( extension, out var type ) && type.IsUncompiled;
		BaseFileSystem.WriteSource = BakedTextures.WriteSource;
	}

	bool clearing;

	readonly HashSet<string> lfsPointersReported = new( StringComparer.OrdinalIgnoreCase );

	const string GitLfsPointer = "this file is a Git LFS pointer, fetch it with git lfs pull";

	// A compiled name reads its source (BaseFileSystem.ReadPath)
	static bool ReadsSource( string file ) => file.EndsWith( "_c" ) && !BaseFileSystem.ReadPath( file ).EndsWith( "_c", StringComparison.OrdinalIgnoreCase );

	// In the editor, a resource whose source is what was just loaded has the hash loading took
	static int? LoadedSourceHash( GameResource resource, string file ) => Application.IsEditor && ReadsSource( file ) ? resource.LoadedJsonHash : null;

	// A source a listing found under its compiled name, which reads itself (BaseFileSystem.ReadPath), is there: it needn't be looked for again
	static bool ReadsListedSource( string file, string source, bool knownToExist ) => knownToExist && source is not null && BaseFileSystem.ReadPath( file ) == BaseFileSystem.ReadPath( source );
}

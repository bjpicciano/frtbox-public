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

	// A compiled name reads its source (BaseFileSystem.ReadPath), so what was just loaded is the source: its hash is the one loading took
	static bool SourceHashKnown( GameResource resource, string file )
	{
		if ( !file.EndsWith( "_c" ) || BaseFileSystem.ReadPath( file ).EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) return false;
		resource.LastSavedSourceHash = resource.LoadedJsonHash;
		return true;
	}
}

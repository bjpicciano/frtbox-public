using System.Collections.Concurrent;

namespace Borealis.Slang;

internal static class OfflineCompiles
{
	static readonly ConcurrentDictionary<string, bool> compilers = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Whether an offline entry's dependencies go unread (<see cref="ShaderCacheFile.TryRead"/>): where no Slang is in <paramref name="slangDirectory"/> to compile a source again (an export), the entry is the only compile there can be, so its dependencies needn't be resolved, read or hashed, and nothing watches them to compile it again.
	/// </summary>
	internal static bool Trusted( IReadOnlyList<SlangOutput> offline, string slangDirectory ) =>
		offline.Count > 0 && !compilers.GetOrAdd( slangDirectory ?? "", directory => CompileCache.InstalledCompiler( directory ) is not null );
}

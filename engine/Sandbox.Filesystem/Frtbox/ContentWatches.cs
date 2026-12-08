namespace Sandbox;

internal static class ContentWatches
{
	/// <summary>An exported game's mounted content and assemblies don't change while it runs, so its aggregate filesystems hold no OS watcher. Filesystems on a folder of their own (data, config, transient) are still watched.</summary>
	internal static bool Disabled { get; set; }

	internal static bool Inert( BaseFileSystem fileSystem ) => Disabled && fileSystem is AggregateFileSystem;
}

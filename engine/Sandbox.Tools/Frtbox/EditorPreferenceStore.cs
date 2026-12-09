using Sandbox;

namespace Frtbox;

// The editor's preferences (tools.json in the checkout's config) are the person's: a run that leaves no user state starts from the defaults and keeps its changes in memory, so a person's camera speed doesn't steer a test and a test's window state doesn't become the person's.
internal static class EditorPreferenceStore
{
	public static BaseFileSystem FileSystem() =>
		UserState.Allows( "reading and saving the editor's preferences", x => Log.Info( x ) ) ? null : new MemoryFileSystem();
}

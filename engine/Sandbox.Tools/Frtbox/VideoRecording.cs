namespace Frtbox;

// Movie Maker's export window starts its export without observing it, so a video it can't record is refused before it starts, with a dialog over the window.
public static class VideoRecording
{
	public static bool Refused()
	{
		NoVideoRecorder.Refused();
		Editor.EditorUtility.DisplayDialog( "Can't Export Video", $"{NoVideoRecorder.Why} Export an image sequence instead." );
		return true;
	}
}

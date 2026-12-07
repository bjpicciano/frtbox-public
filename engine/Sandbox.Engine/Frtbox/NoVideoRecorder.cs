namespace Frtbox;

// s&box encodes video through a closed library, which this engine leaves out (README): its recorder's natives answer nothing, so a VideoWriter would fail on its first use, after its caller has said it started.
internal static class NoVideoRecorder
{
	internal const string Why = "This engine can't record video: that needs a closed library it leaves out.";

	internal static bool Refused()
	{
		Log.Warning( Why );
		return true;
	}
}

namespace Frtbox.Audio;

// Raised on whichever thread hit it, the mixing thread included: handlers must be quick and must not throw.
public static class AudioDiagnostics
{
	public static event Action<string>? Warning;

	internal static void Report( string message )
	{
		try
		{
			Warning?.Invoke( message );
		}
		catch ( Exception )
		{
			// A failing log handler can't be allowed to take the mix down with it.
		}
	}
}

namespace Frtbox.Audio;

public static class AudioRuntime
{
	// Mix pump first, then the streaming thread that decodes ahead for it. Both are background threads; this is for a clean shutdown and for tests.
	public static bool Shutdown( AudioMixPump? pump = null, TimeSpan? timeout = null )
	{
		var wait = timeout ?? TimeSpan.FromSeconds( 2 );
		var stopped = pump?.Stop( wait ) ?? true;
		return StreamingService.Shutdown( wait ) && stopped;
	}

	public static bool IsStreamingThreadRunning => StreamingService.IsRunning;
}

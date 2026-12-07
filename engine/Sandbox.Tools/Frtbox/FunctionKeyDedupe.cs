namespace Frtbox;

// The game's window passes its keys on to Qt, so a function key arrives twice, in either order and frames apart; F8 toggles, so the later arrival is dropped for this long.
internal static class FunctionKeyDedupe
{
	const float Seconds = 0.3f;
	static RealTimeSince sinceQt = 10f;
	static string last;

	public static bool QtIsLater( string key, float sinceGame )
	{
		if ( sinceGame <= Seconds && last == key ) return true;
		sinceQt = 0;
		last = key;
		return false;
	}

	public static bool GameIsLater( string key )
	{
		if ( sinceQt <= Seconds && last == key ) return true;
		last = key;
		return false;
	}
}

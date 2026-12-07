namespace Frtbox;

// Never writes Valve's compiled resource layout: content loads from source only and no compiled file is read back.
internal static class CompiledOutput
{
	// Always true, for if ( Refused( ... ) ) return; ahead of the upstream code that would save one
	public static bool Refused( string what )
	{
		Log.Warning( $"{what} doesn't run on f&rtbox: it saves Valve's compiled resource format, which this engine never reads back." );
		return true;
	}

	public static void Refuse( string api ) =>
		throw new NotSupportedException( $"{api} isn't supported on f&rtbox: it writes Valve's compiled resource format, which this engine never reads back." );
}

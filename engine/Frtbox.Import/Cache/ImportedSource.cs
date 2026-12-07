using System.Text;

namespace Frtbox.Import.Cache;

// Shipped by an export in place of a source it doesn't ship: the source's content hash, so the importer forms the same cache key.
public static class ImportedSource
{
	static readonly byte[] Magic = "FRTBOX-IMPORTED-SOURCE 1\n"u8.ToArray();
	const int HashLength = 64;

	public static byte[] Create( string contentHash )
	{
		if ( contentHash.Length != HashLength || !contentHash.All( Uri.IsHexDigit ) ) throw new ArgumentException( "not a SHA-256 in hex", nameof( contentHash ) );
		return [.. Magic, .. Encoding.ASCII.GetBytes( contentHash.ToLowerInvariant() ), (byte)'\n'];
	}

	public static bool TryRead( ReadOnlySpan<byte> bytes, out string contentHash )
	{
		contentHash = "";
		if ( bytes.Length < Magic.Length + HashLength || !bytes.StartsWith( Magic ) ) return false;
		var hash = Encoding.ASCII.GetString( bytes.Slice( Magic.Length, HashLength ) );
		if ( !hash.All( Uri.IsHexDigit ) ) return false;
		contentHash = hash;
		return true;
	}

	public static string HashOf( ReadOnlySpan<byte> bytes ) => TryRead( bytes, out var hash ) ? hash : ImportCache.HashContent( bytes );
}

using System.Text;

namespace Frtbox.Assets.KeyValues;

// Kept so that saving a modified document doesn't turn a CRLF file into an LF one.
public sealed record TextLayout( string NewLine, bool HasByteOrderMark, bool EndsWithNewLine )
{
	public const char ByteOrderMark = (char)0xFEFF;

	public static TextLayout Default { get; } = new( "\n", false, true );

	public static TextLayout Detect( string text )
	{
		int lf = text.IndexOf( '\n' );
		var newLine = lf > 0 && text[lf - 1] == '\r' ? "\r\n" : "\n";
		return new TextLayout( newLine, text.Length > 0 && text[0] == ByteOrderMark, text.EndsWith( '\n' ) );
	}

	public string Apply( string text )
	{
		if ( !EndsWithNewLine ) text = text.TrimEnd( '\n' );
		if ( NewLine != "\n" ) text = text.Replace( "\n", NewLine );
		return HasByteOrderMark ? ByteOrderMark + text : text;
	}
}

// Write returns the source unchanged while the tree is as read, so saving an untouched asset changes nothing on disk.
public interface ISourceDocument
{
	string? SourceText { get; }

	TextLayout Layout { get; }

	// Costs a parse: call it when saving, not per frame.
	bool IsModified { get; }

	string Write();

	FileStamp? Stamp { get; set; }

	bool ChangedOnDisk( string path ) => Stamp is null || !Stamp.MatchesContent( path );
}

public sealed record FileStamp( long Length, DateTime LastWriteTimeUtc, string Hash )
{
	public static (string Text, FileStamp Stamp) Read( string path )
	{
		// Stat before reading: if the file changes in between, the stamp's time is older than the content, so the next
		// check falls through to the hash, which is of what was actually read.
		var info = new FileInfo( path );
		var time = info.LastWriteTimeUtc;
		var bytes = File.ReadAllBytes( path );
		Frtbox.Assets.Paths.GitLfsPointerException.ThrowIfPointer( bytes, path );
		return (SourceText.Decode( bytes ), new FileStamp( bytes.LongLength, time, HashOf( bytes ) ));
	}

	public bool Matches( string path )
	{
		var info = new FileInfo( path );
		if ( !info.Exists ) return false;
		if ( info.Length == Length && info.LastWriteTimeUtc == LastWriteTimeUtc ) return true;
		return MatchesContent( path );
	}

	public bool MatchesContent( string path )
	{
		var info = new FileInfo( path );
		if ( !info.Exists || info.Length != Length ) return false;

		try
		{
			return HashOf( File.ReadAllBytes( path ) ) == Hash;
		}
		catch ( IOException )
		{
			return false;
		}
	}

	static string HashOf( byte[] bytes ) => Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( bytes ) );
}

// A byte order mark stays in the string and nothing adds one on write, so bytes survive a round trip.
public static class SourceText
{
	static readonly UTF8Encoding Utf8 = new( encoderShouldEmitUTF8Identifier: false );

	public static string Read( string path ) => Utf8.GetString( File.ReadAllBytes( path ) );

	public static string Decode( byte[] bytes ) => Utf8.GetString( bytes );

	public static byte[] Encode( string text ) => Utf8.GetBytes( text );

	public static void Write( string path, string text ) => File.WriteAllBytes( path, Utf8.GetBytes( text ) );
}

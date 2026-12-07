using System;
using System.IO;

namespace Frtbox.Assets.Paths;

// Thrown so the asset falls back as an unreadable file does, with a message saying how to fix the checkout.
public sealed class GitLfsPointerException( string path ) : IOException( $"{Path.GetFileName( path )} is a Git LFS pointer, fetch it with git lfs pull" )
{
	static ReadOnlySpan<byte> Header => "version https://git-lfs.github.com/spec/"u8;

	public string FilePath { get; } = path;

	public static bool IsPointer( ReadOnlySpan<byte> bytes ) => bytes.StartsWith( Header );

	public static void ThrowIfPointer( ReadOnlySpan<byte> bytes, string path )
	{
		if ( IsPointer( bytes ) ) throw new GitLfsPointerException( path );
	}
}

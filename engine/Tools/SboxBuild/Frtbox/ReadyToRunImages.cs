using System;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace Facepunch.Frtbox;

// Self-contained: Sandbox.Test.Unit compiles it in.
internal static class ReadyToRunImages
{
	public static string StoreName( string fileName, byte[] il, string crossgenVersion ) =>
		$"{fileName}.{Convert.ToHexString( SHA256.HashData( [.. il, .. System.Text.Encoding.UTF8.GetBytes( crossgenVersion )] ) )[..16].ToLowerInvariant()}.r2r";

	public enum ImageKind { NotManaged, IlOnly, ReadyToRun, Other }

	public static ImageKind Kind( string path )
	{
		try
		{
			using var stream = File.OpenRead( path );
			using var pe = new PEReader( stream );
			var cor = pe.PEHeaders.CorHeader;
			if ( cor is null ) return ImageKind.NotManaged;
			if ( cor.ManagedNativeHeaderDirectory.Size != 0 ) return ImageKind.ReadyToRun;
			return (cor.Flags & CorFlags.ILOnly) != 0 ? ImageKind.IlOnly : ImageKind.Other;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or BadImageFormatException )
		{
			return ImageKind.NotManaged;
		}
	}

	// Replaces the name, never writes through the file: the build hard-links its outputs, so the file may also be the NuGet cache's copy.
	public static void Put( string image, string dll ) => GameFileLinks.CopyReplacing( image, dll );
}

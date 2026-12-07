using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace Borealis.Slang;

// Offline compiles shared by every checkout on the machine. Self-contained so the unit tests can compile it in.
internal static class SharedShaderStore
{
	public const string Extension = ".slangout";

	public const int KeepPerName = 4;

	public const long MaxBytes = 2L << 30;

	static long stamp;

	public static bool Seed( string store, string output, Func<bool> current )
	{
		var folder = Path.Combine( store, Path.GetFileName( output ) );
		if ( !Directory.Exists( folder ) ) return false;

		List<FileInfo> candidates;
		try { candidates = new DirectoryInfo( folder ).EnumerateFiles( "*" + Extension ).OrderByDescending( x => x.LastWriteTimeUtc ).ToList(); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { return false; }

		foreach ( var candidate in candidates )
		{
			var temporary = $"{output}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
			try
			{
				File.Copy( candidate.FullName, temporary );
				// A time of its own: SlangOutput.At reads records by path, time and length
				File.SetLastWriteTimeUtc( temporary, DateTime.UtcNow.AddTicks( Interlocked.Increment( ref stamp ) ) );
				File.Move( temporary, output, overwrite: true );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				try { File.Delete( temporary ); } catch ( Exception d ) when ( d is IOException or UnauthorizedAccessException ) { }
				continue;
			}

			if ( !current() ) continue;
			try { File.SetLastWriteTimeUtc( candidate.FullName, DateTime.UtcNow ); } catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
			return true;
		}
		return false;
	}

	public static bool Add( string store, string output )
	{
		try
		{
			var bytes = File.ReadAllBytes( output );
			var folder = Path.Combine( store, Path.GetFileName( output ) );
			var target = Path.Combine( folder, Convert.ToHexStringLower( SHA256.HashData( bytes ) )[..32] + Extension );
			if ( File.Exists( target ) ) return false;
			Directory.CreateDirectory( folder );
			var temporary = $"{target}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
			File.WriteAllBytes( temporary, bytes );
			try { File.Move( temporary, target, overwrite: false ); }
			catch ( IOException )
			{
				// Another build added the same record first
				File.Delete( temporary );
				return false;
			}
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { return false; }
	}

	public static void Prune( string store, int keepPerName = KeepPerName, long maxBytes = MaxBytes )
	{
		if ( !Directory.Exists( store ) ) return;
		var kept = new List<FileInfo>();
		foreach ( var folder in new DirectoryInfo( store ).EnumerateDirectories() )
		{
			var files = folder.EnumerateFiles().ToList();
			foreach ( var leftover in files.Where( x => x.Name.EndsWith( ".tmp", StringComparison.Ordinal ) && x.LastWriteTimeUtc < DateTime.UtcNow.AddHours( -1 ) ) ) Remove( leftover );
			var records = files.Where( x => x.Name.EndsWith( Extension, StringComparison.Ordinal ) ).OrderByDescending( x => x.LastWriteTimeUtc ).ToList();
			foreach ( var old in records.Skip( keepPerName ) ) Remove( old );
			kept.AddRange( records.Take( keepPerName ) );
		}

		// Sizes and times as enumerated: a record another build removes meanwhile is simply gone
		var sized = kept.Select( x => (File: x, Length: x.Length, Used: x.LastWriteTimeUtc) ).ToList();
		var total = sized.Sum( x => x.Length );
		foreach ( var (file, length, _) in sized.OrderBy( x => x.Used ) )
		{
			if ( total <= maxBytes ) break;
			if ( Remove( file ) ) total -= length;
		}
	}

	static bool Remove( FileInfo file )
	{
		try
		{
			file.Delete();
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { return false; }
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Facepunch.Frtbox;

// Several checkouts at once are safe: an install is published whole (written beside, then renamed in) and only read afterwards. Self-contained: Sandbox.Test.Unit compiles it in.
internal static class QtGlueInstall
{
	// The editor tests compare it with the checkout's too.
	public const string Stamp = "toolframework2.inputs";

	public const int Keep = 6;

	const string Complete = "complete";
	const string FileList = "files.txt";

	public static string Library => OperatingSystem.IsWindows() ? "toolframework2.dll" : "libtoolframework2.so";

	public static string Abi => OperatingSystem.IsWindows() ? "llvm-mingw" : "gcc";

	// Must find the cache as engine/Tools/NativeDeps and qtglue.py do.
	public static string DepsRoot()
	{
		var set = Environment.GetEnvironmentVariable( "FRTBOX_DEPS" );
		if ( !string.IsNullOrEmpty( set ) ) return set;
		if ( OperatingSystem.IsWindows() ) return Path.Combine( Environment.GetEnvironmentVariable( "LOCALAPPDATA" ) ?? Path.GetTempPath(), "frtbox", "deps" );
		var cache = Environment.GetEnvironmentVariable( "XDG_CACHE_HOME" );
		if ( string.IsNullOrEmpty( cache ) ) cache = Path.Combine( Environment.GetEnvironmentVariable( "HOME" ) ?? Path.GetTempPath(), ".cache" );
		return Path.Combine( cache, "frtbox", "deps" );
	}

	public static string Store( string deps ) => Path.Combine( deps, "qtglue-installs", $"{(OperatingSystem.IsWindows() ? "win64" : "linux")}-{Abi}-Release" );

	// Must equal qtglue.py's glue_inputs_hash.
	public static string InputsHash( string root )
	{
		var glue = Path.Combine( root, "engine", "Native", "qtglue" );
		var defs = Path.Combine( root, "engine", "Definitions" );
		var generator = Path.Combine( root, "engine", "Tools", "InteropGen" );
		var files = Directory.EnumerateFiles( glue, "*", SearchOption.AllDirectories )
			.Where( f => Path.GetRelativePath( glue, f ).Split( Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar ) is var parts && !parts.Contains( ".build" ) && !parts.Contains( "__pycache__" ) && Path.GetFileName( f ) != "README.md" )
			.Append( Path.Combine( defs, "tools.def" ) )
			.Concat( new[] { "tools", "tier3", "common", "resources" }.Select( d => Path.Combine( defs, d ) ).Where( Directory.Exists ).SelectMany( d => Directory.EnumerateFiles( d, "*.def", SearchOption.AllDirectories ) ) )
			// The generator decides the interop hash both sides must agree on
			.Concat( Directory.EnumerateFiles( generator, "*.cs", SearchOption.AllDirectories ).Where( f => Path.GetRelativePath( generator, f ).Split( Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar ) is var parts && !parts.Contains( "bin" ) && !parts.Contains( "obj" ) ) );
		var text = new StringBuilder();
		foreach ( var (rel, file) in files.Where( File.Exists ).Select( f => (Path.GetRelativePath( root, f ).Replace( '\\', '/' ), f) ).OrderBy( x => x.Item1, StringComparer.Ordinal ) )
		{
			var bytes = File.ReadAllBytes( file );
			var lf = new List<byte>( bytes.Length );
			for ( int i = 0; i < bytes.Length; i++ )
				if ( !(bytes[i] == '\r' && i + 1 < bytes.Length && bytes[i + 1] == '\n') ) lf.Add( bytes[i] );
			text.Append( rel ).Append( '\n' ).Append( Convert.ToHexStringLower( SHA256.HashData( lf.ToArray() ) ) ).Append( '\n' );
		}
		return Convert.ToHexStringLower( SHA256.HashData( Encoding.UTF8.GetBytes( text.ToString() ) ) );
	}

	public static bool IsCurrent( string installDir, string hash )
	{
		try
		{
			return File.Exists( Path.Combine( installDir, Library ) ) && File.ReadAllText( Path.Combine( installDir, Stamp ) ).Trim() == hash;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { return false; }
	}

	public enum Outcome { Current, FromStore, Built, Failed }

	public static Outcome Ensure( string installDir, string hash, string store, Func<bool> build, Func<IReadOnlyList<string>> installed, Action<string> log )
	{
		var entry = Path.Combine( store, hash[..Math.Min( 32, hash.Length )] );
		if ( IsCurrent( installDir, hash ) )
		{
			// One built before the store was, or whose entry was pruned: the next checkout takes it from here
			if ( !File.Exists( Path.Combine( entry, Complete ) ) ) Publish( installDir, installed(), store, entry, log );
			return Outcome.Current;
		}

		if ( Restore( entry, installDir, hash, log ) ) return Outcome.FromStore;

		if ( !build() || !IsCurrent( installDir, hash ) ) return Outcome.Failed;
		Publish( installDir, installed(), store, entry, log );
		Prune( store, Keep );
		return Outcome.Built;
	}

	static bool Restore( string entry, string installDir, string hash, Action<string> log )
	{
		try
		{
			if ( !File.Exists( Path.Combine( entry, Complete ) ) || File.ReadAllText( Path.Combine( entry, Stamp ) ).Trim() != hash ) return false;
			var files = File.ReadAllLines( Path.Combine( entry, FileList ) ).Where( x => x.Length > 0 ).ToList();
			foreach ( var file in files )
			{
				var target = Path.Combine( installDir, file );
				Directory.CreateDirectory( Path.GetDirectoryName( target )! );
				GameFileLinks.CopyReplacing( Path.Combine( entry, file ), target );
			}
			GameFileLinks.CopyReplacing( Path.Combine( entry, Stamp ), Path.Combine( installDir, Stamp ) );
			// Most recently used: the last the store prunes
			File.SetLastWriteTimeUtc( Path.Combine( entry, Complete ), DateTime.UtcNow );
			log?.Invoke( $"Qt glue: {files.Count} files from the shared store ({Path.GetFileName( entry )})" );
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			log?.Invoke( $"Qt glue: the shared store's install couldn't be used ({e.Message}), building it" );
			return false;
		}
	}

	static void Publish( string installDir, IReadOnlyList<string> files, string store, string entry, Action<string> log )
	{
		if ( Directory.Exists( entry ) || files.Count == 0 ) return;
		var temporary = Path.Combine( store, $".tmp-{Path.GetFileName( entry )}-{Environment.ProcessId}-{Guid.NewGuid():N}" );
		try
		{
			foreach ( var file in files )
			{
				var target = Path.Combine( temporary, file );
				Directory.CreateDirectory( Path.GetDirectoryName( target )! );
				File.Copy( Path.Combine( installDir, file ), target );
			}
			File.Copy( Path.Combine( installDir, Stamp ), Path.Combine( temporary, Stamp ) );
			File.WriteAllLines( Path.Combine( temporary, FileList ), files.Select( x => x.Replace( '\\', '/' ) ) );
			File.WriteAllText( Path.Combine( temporary, Complete ), "" );
			Directory.Move( temporary, entry );
			log?.Invoke( $"Qt glue: added to the shared store ({Path.GetFileName( entry )})" );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			// Another checkout published the same inputs first, or the store can't be written: the install here stands
			log?.Invoke( $"Qt glue: not added to the shared store ({e.Message})" );
			if ( Directory.Exists( temporary ) ) TryDelete( temporary );
		}
	}

	public static void Prune( string store, int keep )
	{
		if ( !Directory.Exists( store ) ) return;
		foreach ( var dir in new DirectoryInfo( store ).EnumerateDirectories() )
		{
			var leftover = dir.Name.StartsWith( ".tmp-", StringComparison.Ordinal ) && dir.LastWriteTimeUtc < DateTime.UtcNow.AddHours( -1 );
			if ( leftover ) TryDelete( dir.FullName );
		}

		var installs = new DirectoryInfo( store ).EnumerateDirectories()
			.Where( x => !x.Name.StartsWith( '.' ) )
			.Select( x => (Dir: x, Used: File.Exists( Path.Combine( x.FullName, Complete ) ) ? File.GetLastWriteTimeUtc( Path.Combine( x.FullName, Complete ) ) : DateTime.MinValue) )
			.OrderByDescending( x => x.Used )
			.ToList();
		foreach ( var (dir, _) in installs.Skip( keep ) ) TryDelete( dir.FullName );
	}

	static void TryDelete( string dir )
	{
		try { Directory.Delete( dir, true ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
	}

	public static IReadOnlyList<string> Installed( string root, string installDir )
	{
		var manifest = Path.Combine( root, "engine", "Native", "qtglue", ".build", Abi, "install_manifest.txt" );
		var files = new List<string>();
		if ( File.Exists( manifest ) )
		{
			foreach ( var line in File.ReadAllLines( manifest ).Where( x => x.Length > 0 ) )
			{
				var relative = Path.GetRelativePath( installDir, line );
				if ( !relative.StartsWith( "..", StringComparison.Ordinal ) && !Path.IsPathRooted( relative ) && File.Exists( Path.Combine( installDir, relative ) ) ) files.Add( relative );
			}
		}
		if ( Abi == "llvm-mingw" ) files.AddRange( new[] { "libc++.dll", "libunwind.dll" }.Where( x => File.Exists( Path.Combine( installDir, x ) ) ) );
		return files.Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
	}
}

#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

// Compiled into every test project (engine/Tests/Directory.Build.props)
public static class TestTemp
{
	public const string RootName = "frtbox-test";

	public const string RunVariable = "FRTBOX_TEST_TEMP";

	const string OwnerFile = "owner.txt";

	public static readonly TimeSpan MaxAge = TimeSpan.FromDays( 1 );

	public static string Current => Environment.GetEnvironmentVariable( RunVariable ) is { Length: > 0 } run ? run : null;

	public static Run Begin()
	{
		if ( Current is not null ) return null;
		var root = Path.Combine( Path.GetTempPath(), RootName );
		SweepStale( root );

		using var self = Process.GetCurrentProcess();
		var folder = Path.Combine( root, self.Id.ToString() );
		try
		{
			// A folder of the same name is a dead run's whose id this process now has
			if ( Directory.Exists( folder ) ) Delete( folder );
			Directory.CreateDirectory( folder );
			File.WriteAllText( Path.Combine( folder, OwnerFile ), $"{self.Id}\n{self.StartTime.ToUniversalTime().Ticks}\n" );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			return null;
		}

		var run = new Run( folder, Environment.GetEnvironmentVariable( "TMP" ), Environment.GetEnvironmentVariable( "TEMP" ), Environment.GetEnvironmentVariable( "TMPDIR" ) );
		Environment.SetEnvironmentVariable( RunVariable, folder );
		Environment.SetEnvironmentVariable( "TMP", folder );
		Environment.SetEnvironmentVariable( "TEMP", folder );
		if ( !OperatingSystem.IsWindows() ) Environment.SetEnvironmentVariable( "TMPDIR", folder );
		return run;
	}

	public sealed class Run( string folder, string tmp, string temp, string tmpdir ) : IDisposable
	{
		public string Folder { get; } = folder;

		public (long Bytes, int Files, List<string> Left) Result { get; private set; }

		bool disposed;

		public void Dispose()
		{
			if ( disposed ) return;
			disposed = true;
			Environment.SetEnvironmentVariable( "TMP", tmp );
			Environment.SetEnvironmentVariable( "TEMP", temp );
			if ( !OperatingSystem.IsWindows() ) Environment.SetEnvironmentVariable( "TMPDIR", tmpdir );
			Environment.SetEnvironmentVariable( RunVariable, null );
			var (bytes, files) = Size( Folder );
			Result = (bytes, files, Delete( Folder ));
		}
	}

	public static List<(string Folder, long Bytes)> SweepStale( string root )
	{
		var deleted = new List<(string, long)>();
		if ( !Directory.Exists( root ) ) return deleted;
		foreach ( var folder in Directory.EnumerateDirectories( root ) )
		{
			if ( Alive( folder ) ) continue;
			var (bytes, _) = Size( folder );
			if ( Delete( folder ).Count == 0 ) deleted.Add( (folder, bytes) );
		}
		return deleted;
	}

	public static bool Alive( string folder )
	{
		try
		{
			if ( DateTime.UtcNow - Directory.GetCreationTimeUtc( folder ) > MaxAge ) return false;
			var owner = Path.Combine( folder, OwnerFile );
			// A folder made a moment ago may not have its owner file yet
			if ( !File.Exists( owner ) ) return DateTime.UtcNow - Directory.GetCreationTimeUtc( folder ) < TimeSpan.FromMinutes( 1 );
			var lines = File.ReadAllLines( owner );
			if ( lines.Length < 2 || !int.TryParse( lines[0], out var pid ) || !long.TryParse( lines[1], out var ticks ) ) return false;
			using var process = Process.GetProcessById( pid );
			return process.StartTime.ToUniversalTime().Ticks == ticks;
		}
		catch ( Exception e ) when ( e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception )
		{
			// No process has the id (ArgumentException), it exited, or the folder went
			return false;
		}
	}

	public static List<string> Delete( string folder )
	{
		for ( int attempt = 0; ; attempt++ )
		{
			try
			{
				if ( !Directory.Exists( folder ) ) return [];
				// Not through a link a test made: what it points at isn't the run's
				foreach ( var file in Directory.EnumerateFiles( folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint } ) )
				{
					var attributes = File.GetAttributes( file );
					if ( (attributes & FileAttributes.ReadOnly) != 0 ) File.SetAttributes( file, attributes & ~FileAttributes.ReadOnly );
				}
				Directory.Delete( folder, true );
				return [];
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				if ( attempt >= 4 ) return Left( folder );
				Thread.Sleep( 500 * (attempt + 1) );
			}
		}
	}

	static List<string> Left( string folder )
	{
		try { return Directory.Exists( folder ) ? Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ).Take( 20 ).ToList() : []; }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { return [folder]; }
	}

	public static (long Bytes, int Files) Size( string folder )
	{
		long bytes = 0;
		int files = 0;
		try
		{
			var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
			foreach ( var file in new DirectoryInfo( folder ).EnumerateFiles( "*", options ) )
			{
				try { bytes += file.Length; files++; }
				catch ( IOException ) { }
			}
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
		return (bytes, files);
	}
}

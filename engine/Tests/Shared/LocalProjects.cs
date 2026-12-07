#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

public static class LocalProjects
{
	public static string? Find( string name )
	{
		var env = Environment.GetEnvironmentVariable( $"FRTBOX_{name.ToUpperInvariant()}_PATH" );
		return !string.IsNullOrWhiteSpace( env ) && Directory.Exists( env ) ? Path.GetFullPath( env ) : null;
	}

	public static string Require( string name )
		=> Find( name ) ?? throw new AssertInconclusiveException( $"Project '{name}' not found: set FRTBOX_{name.ToUpperInvariant()}_PATH" );

	// Never .git, Artifacts, bin, obj or a compiled *_c file: they can be many gigabytes, and leaving out *_c proves loads come from source.
	public static ProjectCopy WorkingCopy( string project, Action<string>? log = null, string? folder = null )
	{
		SweepStaleCopies();

		var source = Path.GetFullPath( project );
		var root = Directory.CreateTempSubdirectory( ProjectCopy.Prefix ).FullName;
		var copy = new ProjectCopy( root, folder is null ? root : Directory.CreateDirectory( Path.Combine( root, folder ) ).FullName );
		try
		{
			var folders = new HashSet<string>( MountedFolders, StringComparer.OrdinalIgnoreCase );
			foreach ( var file in Directory.EnumerateFiles( source ) )
			{
				if ( IsLink( file ) || IsCompiled( file ) ) continue;
				if ( file.EndsWith( ".sbproj", StringComparison.OrdinalIgnoreCase ) ) folders.UnionWith( FoldersNamedBy( file, source ) );
			}

			foreach ( var file in Directory.EnumerateFiles( source ) )
			{
				if ( IsLink( file ) || IsCompiled( file ) ) continue;
				copy.Bytes += CopyFile( file, Path.Combine( copy.Path, Path.GetFileName( file ) ) );
			}

			foreach ( var dir in Directory.EnumerateDirectories( source ) )
			{
				var name = Path.GetFileName( dir );
				if ( !folders.Contains( name ) || Excluded.Contains( name ) || IsLink( dir ) ) continue;
				copy.Bytes += CopyTree( dir, Path.Combine( copy.Path, name ) );
			}
		}
		catch
		{
			copy.Dispose();
			throw;
		}

		log?.Invoke( $"working copy of {source}: {copy.Bytes / (1024.0 * 1024.0):0.0} MB in {copy.Path}" );
		return copy;
	}

	static readonly string[] MountedFolders = ["Assets", "Code", "Editor", "Libraries", "Localization", "ProjectSettings"];

	static readonly HashSet<string> Excluded = new( StringComparer.OrdinalIgnoreCase ) { ".git", ".vs", ".vscode", ".claude", ".sbox", "Artifacts", "bin", "obj" };

	static bool IsCompiled( string path ) => path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase );

	static bool IsLink( string path ) => (File.GetAttributes( path ) & FileAttributes.ReparsePoint) != 0;

	static IEnumerable<string> FoldersNamedBy( string sbproj, string root )
	{
		var named = new List<string>();
		try
		{
			using var json = JsonDocument.Parse( File.ReadAllText( sbproj ), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } );
			void Walk( JsonElement e )
			{
				if ( e.ValueKind == JsonValueKind.Object ) foreach ( var p in e.EnumerateObject() ) Walk( p.Value );
				else if ( e.ValueKind == JsonValueKind.Array ) foreach ( var v in e.EnumerateArray() ) Walk( v );
				else if ( e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } text )
				{
					var first = text.Replace( '\\', '/' ).Trim( '/' ).Split( '/' )[0];
					if ( first.Length > 0 && first.IndexOfAny( Path.GetInvalidFileNameChars() ) < 0 && Directory.Exists( Path.Combine( root, first ) ) ) named.Add( first );
				}
			}
			Walk( json.RootElement );
		}
		catch ( JsonException )
		{
		}

		return named;
	}

	static long CopyTree( string from, string to )
	{
		Directory.CreateDirectory( to );
		long bytes = 0;
		foreach ( var file in Directory.EnumerateFiles( from ) )
		{
			if ( IsLink( file ) || IsCompiled( file ) ) continue;
			bytes += CopyFile( file, Path.Combine( to, Path.GetFileName( file ) ) );
		}

		foreach ( var dir in Directory.EnumerateDirectories( from ) )
		{
			if ( Excluded.Contains( Path.GetFileName( dir ) ) || IsLink( dir ) ) continue;
			bytes += CopyTree( dir, Path.Combine( to, Path.GetFileName( dir ) ) );
		}

		return bytes;
	}

	static long CopyFile( string from, string to )
	{
		File.Copy( from, to, true );
		// Copies are working copies: a read-only source file must not make the copy undeletable
		File.SetAttributes( to, File.GetAttributes( to ) & ~FileAttributes.ReadOnly );
		return new FileInfo( to ).Length;
	}

	static int swept;

	static void SweepStaleCopies()
	{
		if ( System.Threading.Interlocked.Exchange( ref swept, 1 ) != 0 ) return;

		foreach ( var dir in Directory.EnumerateDirectories( Path.GetTempPath(), ProjectCopy.Prefix + "*" ) )
		{
			if ( Directory.GetLastWriteTimeUtc( dir ) < DateTime.UtcNow.AddDays( -1 ) ) ProjectCopy.Delete( dir );
		}
	}
}

public sealed class ProjectCopy : IDisposable
{
	internal const string Prefix = "frtbox-project-";

	public string Path { get; }

	readonly string root;
	public long Bytes { get; internal set; }

	public string ProjectFile => Directory.GetFiles( Path, "*.sbproj" ).Single();

	internal ProjectCopy( string root, string path )
	{
		this.root = root;
		Path = path;
		AppDomain.CurrentDomain.ProcessExit += OnExit;
	}

	void OnExit( object? sender, EventArgs e ) => Delete( root );

	public void Dispose()
	{
		AppDomain.CurrentDomain.ProcessExit -= OnExit;
		Delete( root );
	}

	internal static void Delete( string path )
	{
		for ( int attempt = 0; attempt < 5 && Directory.Exists( path ); attempt++ )
		{
			try
			{
				foreach ( var file in Directory.EnumerateFiles( path, "*", SearchOption.AllDirectories ) ) File.SetAttributes( file, FileAttributes.Normal );
				Directory.Delete( path, true );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				// A process that just exited can still hold a file for a moment
				System.Threading.Thread.Sleep( 500 );
			}
		}
	}
}


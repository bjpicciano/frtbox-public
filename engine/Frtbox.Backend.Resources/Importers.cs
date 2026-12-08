using System;
using System.IO;
using System.Linq;
using Frtbox.Assets.Paths;
using Frtbox.Backend.FileSystem;
using Frtbox.Import;
using Frtbox.Import.Cache;

namespace Frtbox.Backend.Resources;

internal static class Importers
{
	static readonly object sync = new();
	static AssetImporter current;
	static bool renew;

	public static AssetImporter Current
	{
		get
		{
			var roots = ResourceRoots.Current;
			lock ( sync )
			{
				if ( current is not null && ReferenceEquals( current.Roots, roots ) && !renew ) return current;
				renew = false;
				current = new AssetImporter( roots, new AssetImporterOptions { Cache = Cache(), Redirects = ResourceRoots.Redirects } );
				return current;
			}
		}
	}

	public static void Renew()
	{
		lock ( sync ) renew = true;
		ResourceRoots.FilesChanged();
	}

	static ImportCache Cache()
	{
		var dir = Environment.GetEnvironmentVariable( "FRTBOX_IMPORT_CACHE_DIR" );
		var export = ImportCache.ForExport( Core.Platform.GameFolder );
		// An export also ships its menu's .sbproj, so its baked cache goes first or the menu's project would claim the cache
		if ( string.IsNullOrWhiteSpace( dir ) && File.Exists( Path.Combine( export, ImportCache.BakedFile ) ) ) dir = export;
		if ( string.IsNullOrWhiteSpace( dir ) && ProjectDirectory() is { } project ) dir = ImportCache.ForProject( project );
		if ( string.IsNullOrWhiteSpace( dir ) && Directory.Exists( export ) ) dir = export;
		if ( string.IsNullOrWhiteSpace( dir ) ) return null;

		try { return new ImportCache( dir, log: m => Runtime.Diagnostic( $"import cache: {m}" ) ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or ArgumentException )
		{
			Runtime.Log( $"import cache: {dir} can't be used ({e.Message}); importing without one" );
			return null;
		}
	}

	internal static string ProjectDirectory()
	{
		foreach ( var path in FullFileSystem.SearchPaths.Where( p => !p.IsCloud ).Reverse() )
		{
			var parent = Path.GetDirectoryName( Path.TrimEndingDirectorySeparator( path.FullPath ) );
			if ( parent is not null && Directory.Exists( parent ) && Directory.EnumerateFiles( parent, "*.sbproj" ).Any() ) return parent;
		}

		return null;
	}

	public static string ResourcePathOf( string fullPath ) => ResourceRoots.Locate( fullPath ) ?? AssetPath.Normalize( fullPath );
}

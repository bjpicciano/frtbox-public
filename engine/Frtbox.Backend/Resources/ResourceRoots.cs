using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Frtbox.Assets.Paths;
using Frtbox.Assets.Redirects;
using Frtbox.Backend.FileSystem;

namespace Frtbox.Backend.Resources;

// What native's filesystem searched for GAME paths, later roots shadowing earlier ones; core/asset_redirects.json redirects content we removed
internal static class ResourceRoots
{
	static readonly object sync = new();
	static AssetRoots roots;
	static AssetRedirectTable redirects;
	static int version;

	static ResourceRoots()
	{
		FullFileSystem.Changed += Invalidate;
	}

	public static int Version => Volatile.Read( ref version );

	public static AssetRoots Current
	{
		get
		{
			lock ( sync ) return roots ??= Build();
		}
	}

	public static AssetRedirectTable Redirects
	{
		get
		{
			lock ( sync ) return redirects ??= LoadRedirects();
		}
	}

	public static List<AssetRoot> MountOrder()
	{
		var game = Core.Platform.GameFolder;
		var mounts = AssetRoots.EngineMountOrder( game );
		foreach ( var path in FullFileSystem.SearchPaths )
		{
			// A project's libraries (Libraries/<name> with its own .sbproj) are mounted under it, as the editor mounts them
			if ( !path.IsCloud ) mounts.AddRange( Libraries( path.FullPath ) );
			mounts.Add( new AssetRoot( path.Ident, path.FullPath ) );
		}

		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var result = new List<AssetRoot>();

		// A path added again later moves to its later place in the order
		for ( int i = mounts.Count - 1; i >= 0; i-- )
		{
			var full = Path.TrimEndingDirectorySeparator( Path.GetFullPath( mounts[i].FullPath ) );
			if ( Directory.Exists( full ) && seen.Add( full ) ) result.Insert( 0, mounts[i] with { FullPath = full } );
		}

		return result;
	}

	static IEnumerable<AssetRoot> Libraries( string assets )
	{
		var project = Path.GetDirectoryName( Path.TrimEndingDirectorySeparator( assets ) );
		var libraries = project is null ? null : Path.Combine( project, "Libraries" );
		if ( libraries is null || !Directory.Exists( libraries ) ) yield break;
		foreach ( var library in Directory.EnumerateDirectories( libraries ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			var folder = Path.Combine( library, "Assets" );
			if ( Directory.Exists( folder ) && Directory.EnumerateFiles( library, "*.sbproj" ).Any() ) yield return new AssetRoot( $"library:{Path.GetFileName( library )}", folder );
		}
	}

	// The editor's temporary folder comes first, so last searched, as native's search path has it: tools make resources there (Shader Graph's preview textures) and load them by their path in it. It isn't in MountOrder, which is also where shaders' includes are found.
	static AssetRoots Build() => AssetRoots.FromMountOrder( [.. EditorTemporary(), .. MountOrder()] );

	static IEnumerable<AssetRoot> EditorTemporary()
	{
		if ( EditorTemporaryFolder is { } folder && Directory.Exists( folder ) ) yield return new AssetRoot( "editortemporary", folder );
	}

	// game/.source2/temp in the editor, full and without a trailing separator; null elsewhere
	public static string EditorTemporaryFolder => Runtime.Mode.HasFlag( HostMode.Editor ) ? Path.TrimEndingDirectorySeparator( Path.GetFullPath( Path.Combine( Core.Platform.GameFolder, ".source2", "temp" ) ) ) : null;

	public static bool InEditorTemporary( string fullPath ) => EditorTemporaryFolder is { } folder && Path.GetFullPath( fullPath ).StartsWith( folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase );

	static AssetRedirectTable LoadRedirects()
	{
		var file = Path.Combine( Core.Platform.GameFolder, "core", AssetRedirectTable.CoreFile );
		if ( !File.Exists( file ) ) return AssetRedirectTable.Empty;

		try { return AssetRedirectTable.Load( file ); }
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or AssetRedirectException or System.Text.Json.JsonException )
		{
			Runtime.Log( $"resources: {file}: {e.Message}" );
			return AssetRedirectTable.Empty;
		}
	}

	public static void Invalidate()
	{
		lock ( sync )
		{
			roots?.Invalidate();
			roots = null;
		}

		Interlocked.Increment( ref version );
	}

	public static void FilesChanged()
	{
		lock ( sync ) roots?.Invalidate();
		Interlocked.Increment( ref version );
	}

	public static string Resolve( string resourcePath )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) ) return null;

		try
		{
			var r = Current.Resolve( resourcePath );
			return r.Found ? r.FullPath : null;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException )
		{
			return null;
		}
	}

	public static string Locate( string fullPath )
	{
		if ( string.IsNullOrWhiteSpace( fullPath ) ) return null;

		try { return Current.Locate( Path.GetFullPath( fullPath ) )?.Path; }
		catch ( Exception e ) when ( e is IOException or ArgumentException or NotSupportedException ) { return null; }
	}
}

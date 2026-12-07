using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.FileSystem;

internal sealed class FullFileSystem : IFullFileSystemStatic
{
	public sealed record SearchPath( string Ident, string FullPath, bool IsCloud );

	static readonly object sync = new();
	static readonly List<SearchPath> paths = [];
	static readonly Dictionary<(string Path, string PathId), string> symlinks = [];

	public static event Action Changed;

	public static IReadOnlyList<SearchPath> SearchPaths
	{
		get { lock ( sync ) return [.. paths]; }
	}

	static string Key( string path ) => (path ?? "").Replace( '\\', '/' ).Trim( '/' ).ToLowerInvariant();

	bool IFullFileSystemStatic.FileExists( string pFileName, string pathID ) => SearchPathGroups.FileExists( pFileName, pathID );

	void IFullFileSystemStatic.ResetProjectPaths( bool includeCloudAssets )
	{
		lock ( sync ) paths.RemoveAll( x => !x.IsCloud || includeCloudAssets );
		Changed?.Invoke();
	}

	void IFullFileSystemStatic.AddProjectPath( string ident, string fullPath ) => Add( ident, fullPath, false );
	void IFullFileSystemStatic.AddCloudPath( string ident, string fullPath ) => Add( ident, fullPath, true );

	static void Add( string ident, string fullPath, bool cloud )
	{
		if ( string.IsNullOrWhiteSpace( fullPath ) ) return;

		var full = Path.GetFullPath( fullPath );
		lock ( sync )
		{
			// Adding a path again under the same ident replaces it, as a project's assets path moves when it's reloaded
			paths.RemoveAll( x => string.Equals( x.Ident, ident, StringComparison.OrdinalIgnoreCase ) || string.Equals( Path.TrimEndingDirectorySeparator( x.FullPath ), Path.TrimEndingDirectorySeparator( full ), StringComparison.OrdinalIgnoreCase ) );
			paths.Add( new SearchPath( ident ?? "", full, cloud ) );
		}

		Changed?.Invoke();
	}

	string IFullFileSystemStatic.GetSymLink( string pPath, string pathID )
	{
		lock ( sync ) return symlinks.TryGetValue( (Key( pPath ), (pathID ?? "").ToUpperInvariant()), out var real ) ? real : null;
	}

	void IFullFileSystemStatic.AddSymLink( string pPath, string pathID, string realPath )
	{
		lock ( sync ) symlinks[(Key( pPath ), (pathID ?? "").ToUpperInvariant())] = realPath;
	}

	void IFullFileSystemStatic.RemoveSymLink( string pPath, string pathID )
	{
		lock ( sync ) symlinks.Remove( (Key( pPath ), (pathID ?? "").ToUpperInvariant()) );
	}

	internal static void Clear()
	{
		lock ( sync )
		{
			paths.Clear();
			symlinks.Clear();
		}
	}

	internal static bool Contains( string fullPath )
	{
		lock ( sync ) return paths.Any( x => string.Equals( x.FullPath, fullPath, StringComparison.OrdinalIgnoreCase ) );
	}
}

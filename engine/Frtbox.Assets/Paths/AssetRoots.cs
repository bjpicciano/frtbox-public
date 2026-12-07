namespace Frtbox.Assets.Paths;

public sealed record AssetRoot( string Name, string FullPath )
{
	public override string ToString() => $"{Name} ({FullPath})";
}

public enum AssetResolutionStatus
{
	Found,

	// Upstream ships this content, but the repo tracks no binary art.
	UntrackedSource,

	Missing,

	Empty,
}

public readonly record struct AssetResolution( string Reference, string Path, AssetResolutionStatus Status, AssetRoot? Root, string? FullPath )
{
	public bool Found => Status == AssetResolutionStatus.Found;
}

// Looks up as the engine's mounted filesystem does: the first root wins and names ignore case on every OS.
public sealed class AssetRoots
{
	readonly AssetRoot[] searchOrder;
	readonly RootIndex?[] indexes;
	readonly Lock indexLock = new();

	public AssetRoots( IEnumerable<AssetRoot> searchOrder )
	{
		this.searchOrder = [.. searchOrder.Select( x => x with { FullPath = System.IO.Path.GetFullPath( x.FullPath ) } )];
		indexes = new RootIndex?[this.searchOrder.Length];
	}

	public IReadOnlyList<AssetRoot> SearchOrder => searchOrder;

	public static AssetRoots FromMountOrder( IEnumerable<AssetRoot> mountOrder ) => new( mountOrder.Reverse() );

	// What EngineFileSystem.Initialize mounts outside standalone.
	public static List<AssetRoot> EngineMountOrder( string gameDirectory )
	{
		(string Name, string Path)[] roots = [("core", "core"), ("citizen", "addons/citizen/Assets"), ("content", "addons/content/Assets")];
		return [.. roots.Select( x => new AssetRoot( x.Name, System.IO.Path.GetFullPath( System.IO.Path.Combine( gameDirectory, x.Path ) ) ) ).Where( x => System.IO.Directory.Exists( x.FullPath ) )];
	}

	public static AssetRoots ForProject( string gameDirectory, string projectDirectory )
	{
		var mounts = EngineMountOrder( gameDirectory );
		var libraries = System.IO.Path.Combine( projectDirectory, "Libraries" );
		if ( System.IO.Directory.Exists( libraries ) )
		{
			foreach ( var library in System.IO.Directory.EnumerateDirectories( libraries ).Order( StringComparer.OrdinalIgnoreCase ) )
			{
				var assets = System.IO.Path.Combine( library, "Assets" );
				if ( System.IO.Directory.EnumerateFiles( library, "*.sbproj" ).Any() && System.IO.Directory.Exists( assets ) )
					mounts.Add( new AssetRoot( $"library:{System.IO.Path.GetFileName( library )}", assets ) );
			}
		}

		var projectAssets = System.IO.Path.Combine( projectDirectory, "Assets" );
		if ( System.IO.Directory.Exists( projectAssets ) )
			mounts.Add( new AssetRoot( "project", projectAssets ) );

		return Dedupe( mounts );
	}

	public AssetRoots WithFirst( AssetRoot root )
	{
		var full = System.IO.Path.GetFullPath( root.FullPath );
		if ( searchOrder.Length > 0 && SamePath( searchOrder[0].FullPath, full ) ) return this;

		var roots = new AssetRoots( [root, .. searchOrder.Where( x => !SamePath( x.FullPath, full ) )] );
		for ( int i = 0; i < searchOrder.Length; i++ )
		{
			int j = Array.FindIndex( roots.searchOrder, x => SamePath( x.FullPath, searchOrder[i].FullPath ) );
			if ( j >= 0 ) roots.indexes[j] = indexes[i];
		}
		return roots;
	}

	static AssetRoots Dedupe( List<AssetRoot> mountOrder )
	{
		var seen = new List<AssetRoot>();
		for ( int i = mountOrder.Count - 1; i >= 0; i-- )
			if ( !seen.Any( x => SamePath( x.FullPath, mountOrder[i].FullPath ) ) ) seen.Add( mountOrder[i] );
		return new AssetRoots( seen );
	}

	// Folders, unlike resource names, are as case-sensitive as the OS makes them.
	static readonly StringComparison FolderComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	static bool SamePath( string a, string b ) => string.Equals( System.IO.Path.TrimEndingDirectorySeparator( a ), System.IO.Path.TrimEndingDirectorySeparator( b ), FolderComparison );

	public void Invalidate()
	{
		lock ( indexLock ) Array.Clear( indexes );
	}

	public AssetResolution Resolve( string reference, string? relativeToDirectory )
	{
		var result = Resolve( reference );
		if ( result.Found || string.IsNullOrEmpty( relativeToDirectory ) || result.Status == AssetResolutionStatus.Empty ) return result;

		var relative = Resolve( AssetPath.Combine( relativeToDirectory, result.Path ) );
		return relative.Status == AssetResolutionStatus.Missing ? result : relative with { Reference = reference };
	}

	public AssetResolution Resolve( string reference )
	{
		var path = AssetPath.Normalize( reference );
		if ( path.Length == 0 ) return new AssetResolution( reference, path, AssetResolutionStatus.Empty, null, null );
		if ( AssetPath.EscapesRoot( path ) ) return new AssetResolution( reference, path, AssetResolutionStatus.Missing, null, null );

		var candidates = AssetPath.SourceCandidates( path );
		foreach ( var candidate in candidates )
		{
			var key = candidate.ToLowerInvariant();
			for ( int i = 0; i < searchOrder.Length; i++ )
			{
				if ( Index( i ).Files.TryGetValue( key, out var relative ) )
					return new AssetResolution( reference, candidate, AssetResolutionStatus.Found, searchOrder[i], System.IO.Path.Combine( searchOrder[i].FullPath, relative.Replace( '/', System.IO.Path.DirectorySeparatorChar ) ) );
			}
		}

		foreach ( var candidate in candidates )
		{
			var key = candidate.ToLowerInvariant();
			for ( int i = 0; i < searchOrder.Length; i++ )
			{
				if ( Index( i ).Sidecars.Contains( key ) )
					return new AssetResolution( reference, candidate, AssetResolutionStatus.UntrackedSource, searchOrder[i], null );
			}
		}

		return new AssetResolution( reference, path, AssetResolutionStatus.Missing, null, null );
	}

	public (AssetRoot Root, string Path)? Locate( string fullPath )
	{
		var full = System.IO.Path.GetFullPath( fullPath );
		foreach ( var root in searchOrder )
		{
			// Most roots don't hold it: a prefix test first, as a relative path costs far more on every lookup
			if ( !full.StartsWith( root.FullPath, StringComparison.OrdinalIgnoreCase ) ) continue;
			var relative = System.IO.Path.GetRelativePath( root.FullPath, full );
			if ( relative.StartsWith( "..", StringComparison.Ordinal ) || System.IO.Path.IsPathRooted( relative ) ) continue;
			return (root, relative.Replace( '\\', '/' ));
		}
		return null;
	}

	public IEnumerable<string> Files( AssetRoot root )
	{
		int i = Array.IndexOf( searchOrder, root );
		if ( i < 0 ) throw new ArgumentException( $"{root} isn't one of these roots" );
		return Index( i ).Files.Values;
	}

	RootIndex Index( int i )
	{
		var index = Volatile.Read( ref indexes[i] );
		if ( index is not null ) return index;

		lock ( indexLock )
		{
			index = indexes[i] ??= RootIndex.Read( searchOrder[i].FullPath );
		}
		return index;
	}

	sealed class RootIndex
	{
		public Dictionary<string, string> Files { get; } = new( StringComparer.Ordinal );

		public HashSet<string> Sidecars { get; } = new( StringComparer.Ordinal );

		public static RootIndex Read( string directory )
		{
			var index = new RootIndex();
			if ( !System.IO.Directory.Exists( directory ) ) return index;

			// Links and junctions are skipped: a junction loop would recurse forever, and the importer refuses files reached through one anyway.
			var options = new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = System.IO.FileAttributes.ReparsePoint };
			int prefix = System.IO.Path.TrimEndingDirectorySeparator( directory ).Length + 1;
			foreach ( var file in System.IO.Directory.EnumerateFiles( directory, "*", options ) )
			{
				var relative = file[prefix..].Replace( '\\', '/' );
				if ( relative.EndsWith( ".meta", StringComparison.OrdinalIgnoreCase ) )
				{
					index.Sidecars.Add( relative[..^5].ToLowerInvariant() );
					continue;
				}

				// Compiled files are never read (hard rule), so they aren't resources here either.
				if ( AssetPath.IsCompiled( relative ) ) continue;

				// When two files differ only by case (possible on Linux), the first one listed wins.
				index.Files.TryAdd( relative.ToLowerInvariant(), relative );
			}

			index.Sidecars.ExceptWith( index.Files.Keys );
			return index;
		}
	}
}

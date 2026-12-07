using System.IO;
using System.Linq;
using System.Threading;

namespace Borealis.Source2;

/// <summary>
/// Finds Source 2 resources on the engine's GAME search path. Compiled resources use the <c>_c</c> suffix.
/// </summary>
public sealed partial class ContentFiles
{
	// f&rtbox: partial for the content source (ContentFiles.Source.cs). Without the members that read a compiled file or a
	// VPK package (Read, TryRead, TryReadPrefix, AddPackage): content other than a shader's compile comes from Source.
	// Publish replacement arrays under the lock so readers can search a stable snapshot without locking.
	readonly object gate = new();
	string[] roots = [];
	int listChanges;

	void Append<T>( ref T[] list, T item )
	{
		lock ( gate )
		{
			Volatile.Write( ref list, [.. list, item] );
			listChanges++;
		}
	}

	/// <summary>
	/// Supplies the host mount version for <see cref="Version"/>. Increment it when <see cref="Resolve"/> or
	/// <see cref="ResolveSource"/> may return different files. Null represents a fixed mount list.
	/// </summary>
	public Func<long> SourcesVersion { get; set; }

	/// <summary>
	/// Identifies the current search paths and host mounts. Retry cached misses when this value changes.
	/// </summary>
	public (int Lists, long Sources) Version => (Volatile.Read( ref listChanges ), SourcesVersion?.Invoke() ?? 0);

	/// <summary>Search the supplied folders in order.</summary>
	public ContentFiles( params string[] roots )
	{
		foreach ( var root in roots ) Add( root );
	}

	/// <summary>The folders searched.</summary>
	public IReadOnlyList<string> Roots => roots;

	/// <summary>Search another folder, after the others.</summary>
	public void Add( string root )
	{
		if ( Directory.Exists( root ) ) Append( ref roots, Path.GetFullPath( root ) );
	}

	string[] fallbacks = [];

	/// <summary>
	/// <c>Find(path)</c> searches these folders before mounts. <c>Find(path, out fromRoot)</c> searches them after mounts.
	/// </summary>
	public IReadOnlyList<string> Fallbacks => fallbacks;

	/// <summary>Search another folder after the others (<see cref="Fallbacks"/>).</summary>
	public void AddFallback( string root )
	{
		if ( Directory.Exists( root ) ) Append( ref fallbacks, Path.GetFullPath( root ) );
	}

	/// <summary>
	/// Walk up from <paramref name="start"/>, checking each <c>game</c> child first. Use the first directory with
	/// <c>core/shaders</c>, or return an empty search path.
	/// </summary>
	public static ContentFiles FindGame( string start = null )
	{
		var directory = new DirectoryInfo( start ?? AppContext.BaseDirectory );
		while ( directory is not null )
		{
			foreach ( var game in (string[])[Path.Combine( directory.FullName, "game" ), directory.FullName] )
			{
				var core = Path.Combine( game, "core" );
				if ( !Directory.Exists( Path.Combine( core, "shaders" ) ) ) continue;
				var files = new ContentFiles( core, Path.Combine( game, "addons", "citizen", "Assets" ) );
				files.AddFallback( Path.Combine( game, "addons", "content", "Assets" ) );
				files.AddFallback( Path.Combine( game, "addons", "menu", "Assets" ) );
				return files;
			}

			directory = directory.Parent;
		}

		return new ContentFiles();
	}

	long resolveFailures;

	/// <summary>
	/// Record a transient mount read failure so concurrent lookups can retry.
	/// </summary>
	internal void ResolveFailed() => Interlocked.Increment( ref resolveFailures );

	/// <summary>A change during a lookup means a mount read failed and the result may be incomplete.</summary>
	internal long ResolveFailures => Interlocked.Read( ref resolveFailures );

	/// <summary>
	/// Asked after the folders: where the host's own file system has a compiled file on disk, or null. A game package's
	/// files are named by their hash on disk, so only the host knows where its paths are.
	/// </summary>
	public Func<string, string> Resolve { get; set; }

	// Cache compiled names across repeated texture streaming requests.
	readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> compiledNames = new( StringComparer.Ordinal );

	/// <summary>
	/// <paramref name="path"/> with forward slashes, no leading slash and <c>_c</c> appended unless it's there, or null when
	/// the name would leave the folder it's looked up in.
	/// </summary>
	string CompiledName( string path )
	{
		if ( compiledNames.TryGetValue( path, out var name ) ) return name;
		name = path.Replace( '\\', '/' ).TrimStart( '/' );
		if ( !name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) name += "_c";
		// f&rtbox: the only compiled file looked for is this engine's own Slang compile of a shader, never a Source 2 _c file
		if ( !name.EndsWith( ".shader_c", StringComparison.OrdinalIgnoreCase ) ) name = null;
		if ( !IsContainedName( name ) ) name = null;
		compiledNames.TryAdd( path, name );
		return name;
	}

	// Any full folder works: a relative name normalizes the same way below every search folder.
	static readonly string Anchor = Path.Join( Path.GetFullPath( AppContext.BaseDirectory ), "content-root" ) + Path.DirectorySeparatorChar;

	/// <summary>
	/// Whether a relative resource name stays below the folder it's combined with: not rooted, and no <c>..</c> that climbs
	/// out once the path is normalized.
	/// </summary>
	internal static bool IsContainedName( string name )
	{
		if ( string.IsNullOrEmpty( name ) || Path.IsPathRooted( name ) ) return false;
		var full = Path.GetFullPath( name, Anchor );
		return full.Length > Anchor.Length && full.StartsWith( Anchor, StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>
	/// The full path of a resource's compiled file (<c>_c</c> appended unless it's there), or null.
	/// </summary>
	public string Find( string path ) => Find( path, out _, foldersFirst: true );

	/// <summary>
	/// Find a compiled shader and report whether it came from a primary folder. Mounted shaders take precedence over fallbacks.
	/// </summary>
	public string Find( string path, out bool fromRoot ) => Find( path, out fromRoot, foldersFirst: false );

	string Find( string path, out bool fromRoot, bool foldersFirst )
	{
		fromRoot = false;
		if ( string.IsNullOrEmpty( path ) ) return null;
		path = CompiledName( path );
		if ( path is null ) return null;

		foreach ( var root in roots )
		{
			var full = Path.Combine( root, path );
			if ( !File.Exists( full ) ) continue;
			fromRoot = true;
			return full;
		}

		if ( foldersFirst && InFallback( path ) is { } early ) return early;
		if ( Resolve?.Invoke( path ) is { } resolved && File.Exists( resolved ) ) return MostOf( resolved );
		return foldersFirst ? null : InFallback( path );
	}

	string InFallback( string path )
	{
		foreach ( var root in fallbacks )
		{
			var full = Path.Combine( root, path );
			if ( File.Exists( full ) ) return full;
		}

		return null;
	}

	/// <summary>
	/// Resolves a mounted source file to its local path, or null. The host lays out package files by name alongside
	/// their imports and compiled modules.
	/// </summary>
	public Func<string, string> ResolveSource { get; set; }

	/// <summary>
	/// Find a source file by its exact name in the primary folders, host mounts, then fallback folders. Returns null on a miss.
	/// </summary>
	public string FindSource( string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return null;
		path = path.Replace( '\\', '/' ).TrimStart( '/' );
		if ( !IsContainedName( path ) ) return null;
		foreach ( var root in roots )
		{
			var full = Path.Combine( root, path );
			if ( File.Exists( full ) ) return full;
		}

		if ( ResolveSource?.Invoke( path ) is { } resolved && File.Exists( resolved ) ) return resolved;
		return InFallback( path );
	}

	/// <summary>
	/// Prefer the longer texture prefix when the downloader has published finer mips in a <c>.resident</c> file.
	/// </summary>
	static string MostOf( string file )
	{
		if ( !file.EndsWith( ".vtex_c", StringComparison.OrdinalIgnoreCase ) ) return file;
		var resident = new FileInfo( file + ".resident" );
		return resident.Exists && resident.Length > new FileInfo( file ).Length ? file + ".resident" : file;
	}
}

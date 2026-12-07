namespace Frtbox.Import;

// A project can't make the importer read elsewhere on the machine by naming ../, an absolute path, or a folder that is a junction.
public static class PathGuard
{
	static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> folders = new( OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal );

	public static string? Refusal( string root, string fullPath )
	{
		string rootFull, file;
		try
		{
			rootFull = Path.TrimEndingDirectorySeparator( Path.GetFullPath( root ) );
			file = Path.GetFullPath( fullPath );
		}
		catch ( Exception e ) when ( e is ArgumentException or NotSupportedException or PathTooLongException or IOException )
		{
			return $"the path is not valid ({e.Message})";
		}
		var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		if ( !file.StartsWith( rootFull + Path.DirectorySeparatorChar, comparison ) ) return "refused: it is outside its asset root";
		try
		{
			// The file itself every time; each folder above it once per process (a scene's thousands of lookups share a few
			// hundred folders, and asking the file system for each of them every time made the check most of a load's cost)
			for ( var path = file; path.Length > rootFull.Length; path = Path.GetDirectoryName( path )! )
			{
				var linked = path == file ? File.GetAttributes( path ).HasFlag( FileAttributes.ReparsePoint )
					: folders.GetOrAdd( path, static p => File.GetAttributes( p ).HasFlag( FileAttributes.ReparsePoint ) );
				if ( linked ) return "refused: it is reached through a link or junction";
			}
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			return $"it cannot be read ({e.Message})";
		}
		return null;
	}
}

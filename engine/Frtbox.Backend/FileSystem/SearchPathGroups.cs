using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Frtbox.Backend.FileSystem;

internal static class SearchPathGroups
{
	sealed class Entry( string root, string group )
	{
		public string Root { get; } = root;
		public string Group { get; } = group;

		public HashSet<string> Prefixes { get; set; } = [];
	}

	static readonly object sync = new();
	static readonly List<Entry> entries = [];

	static string Root( string path ) => Path.TrimEndingDirectorySeparator( Path.GetFullPath( path ) );

	static string Relative( string path ) => path.Replace( '\\', '/' ).TrimStart( '/' );

	static Entry Find( string root, string group ) => entries.FirstOrDefault( x =>
		string.Equals( x.Group, group, StringComparison.OrdinalIgnoreCase ) && string.Equals( x.Root, root, StringComparison.OrdinalIgnoreCase ) );

	static Entry Get( string path, string group, bool head )
	{
		var root = Root( path );
		var entry = Find( root, group );
		if ( entry is not null ) return entry;

		entry = new Entry( root, group ?? "" );
		if ( head ) entries.Insert( 0, entry );
		else entries.Add( entry );
		return entry;
	}

	public static void Add( string path, string group, bool head )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return;
		lock ( sync ) Get( path, group, head ).Prefixes = null;
	}

	public static void AddPrefixed( string path, string group, bool head, string prefix )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return;

		var folder = Relative( prefix ?? "" ).Trim( '/' ).ToLowerInvariant();
		lock ( sync )
		{
			var entry = Get( path, group, head );
			if ( folder.Length == 0 ) entry.Prefixes = null;
			else entry.Prefixes?.Add( folder + "/" );
		}
	}

	public static bool Remove( string path, string group )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return false;
		lock ( sync ) return entries.Remove( Find( Root( path ), group ) );
	}

	public static bool FileExists( string file, string group )
	{
		if ( string.IsNullOrWhiteSpace( file ) ) return false;
		if ( Path.IsPathFullyQualified( file ) ) return File.Exists( file );

		var relative = Relative( file );
		var lower = relative.ToLowerInvariant();
		Entry[] candidates;
		lock ( sync ) candidates = entries.Where( x => string.IsNullOrEmpty( group ) || string.Equals( x.Group, group, StringComparison.OrdinalIgnoreCase ) ).ToArray();

		foreach ( var entry in candidates )
		{
			var prefixes = entry.Prefixes;
			if ( prefixes is not null && !prefixes.Any( p => lower.StartsWith( p, StringComparison.Ordinal ) ) ) continue;
			if ( Resolve( entry.Root, relative ) is not null ) return true;
		}
		return false;
	}

	// Folder and file names match without regard to case, as native's do
	static string Resolve( string root, string relative )
	{
		var direct = Path.Combine( root, relative );
		if ( File.Exists( direct ) ) return direct;
		if ( OperatingSystem.IsWindows() || !Directory.Exists( root ) ) return null;

		var current = root;
		var parts = relative.Split( '/', StringSplitOptions.RemoveEmptyEntries );
		for ( var i = 0; i < parts.Length; i++ )
		{
			var last = i == parts.Length - 1;
			var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = false };
			var match = last ? Directory.EnumerateFiles( current, parts[i], options ).FirstOrDefault() : Directory.EnumerateDirectories( current, parts[i], options ).FirstOrDefault();
			if ( match is null ) return null;
			current = match;
		}
		return current;
	}

	internal static void Clear()
	{
		lock ( sync ) entries.Clear();
	}
}

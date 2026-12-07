using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Frtbox;

// s&box's editor may open the same project and writes its IDE files under upstream's names, so ours take names of their own, and files an IDE finds by a fixed name are written only where we wrote them last (WriteShared).
public static class IdeFiles
{
	const string Suffix = ".frtbox";

	// Upstream's project file in the same folder excludes this and restores beside it
	public const string IntermediatePath = "obj/frtbox/";

	static readonly string Record = Path.Combine( ".sbox", "frtbox", "ide.json" );

	// Outside the engine folder: a project s&box's editor may open too
	public static bool IsShared( string path, string engineRoot )
	{
		if ( string.IsNullOrEmpty( engineRoot ) ) return true;

		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		var full = Path.TrimEndingDirectorySeparator( Path.GetFullPath( path ) );
		var root = Path.TrimEndingDirectorySeparator( Path.GetFullPath( engineRoot ) );
		return !(string.Equals( full, root, comparison ) || full.StartsWith( root + Path.DirectorySeparatorChar, comparison ) || full.StartsWith( root + Path.AltDirectorySeparatorChar, comparison ));
	}

	public static string SolutionFile( string projectRoot, string ident, string engineRoot )
		=> Path.Combine( projectRoot, IsShared( projectRoot, engineRoot ) ? $"{ident}{Suffix}.slnx" : $"{ident}.slnx" );

	public static string ProjectFile( string folder, string name, string engineRoot )
		=> Path.Combine( folder, IsShared( folder, engineRoot ) ? $"{name}{Suffix}.csproj" : $"{name}.csproj" );

	public static string[] Preferred( IEnumerable<string> solutions )
	{
		var all = solutions.ToArray();
		var ours = all.Where( x => Path.GetFileNameWithoutExtension( x ).EndsWith( Suffix, StringComparison.OrdinalIgnoreCase ) ).ToArray();
		return ours.Length > 0 ? ours : all;
	}

	public static bool WriteShared( string projectRoot, string path, string contents, Action<string> log = null )
	{
		var key = Path.GetRelativePath( projectRoot, path ).Replace( '\\', '/' );
		var written = Read( projectRoot );
		var hash = Hash( Encoding.UTF8.GetBytes( contents ) );

		try
		{
			if ( File.Exists( path ) )
			{
				var current = File.ReadAllBytes( path );
				var same = Hash( current ) == hash;
				if ( !same && (!written.TryGetValue( key, out var ours ) || ours != Hash( current )) )
				{
					log?.Invoke( $"Leaving {path} as it is: something other than this editor wrote it" );
					return false;
				}

				if ( same )
				{
					if ( written.GetValueOrDefault( key ) != hash ) Save( projectRoot, written, key, hash );
					return true;
				}
			}

			var folder = Path.GetDirectoryName( path );
			if ( !string.IsNullOrEmpty( folder ) ) Directory.CreateDirectory( folder );
			File.WriteAllText( path, contents );
			Save( projectRoot, written, key, hash );
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			log?.Invoke( $"Couldn't update {path}: {e.Message}" );
			return false;
		}
	}

	static string Hash( byte[] bytes ) => Convert.ToHexString( SHA256.HashData( bytes ) );

	static Dictionary<string, string> Read( string projectRoot )
	{
		try
		{
			var path = Path.Combine( projectRoot, Record );
			if ( File.Exists( path ) )
				return JsonSerializer.Deserialize<Dictionary<string, string>>( File.ReadAllText( path ) ) ?? [];
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or JsonException )
		{
		}

		return [];
	}

	static void Save( string projectRoot, Dictionary<string, string> written, string key, string hash )
	{
		written[key] = hash;
		var path = Path.Combine( projectRoot, Record );
		Directory.CreateDirectory( Path.GetDirectoryName( path ) );
		var temporary = $"{path}.{Environment.ProcessId}.tmp";
		File.WriteAllText( temporary, JsonSerializer.Serialize( written.OrderBy( x => x.Key, StringComparer.Ordinal ).ToDictionary(), new JsonSerializerOptions { WriteIndented = true } ) );
		File.Move( temporary, path, true );
	}
}

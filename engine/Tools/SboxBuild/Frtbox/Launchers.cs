using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Facepunch.Frtbox;

// The launcher in game/ is a hard link to the solution build's apphost, so staleness is judged on the build's own kept copy, which is put back over it. Self-contained: Sandbox.Test.Unit compiles it in.
internal static class Launchers
{
	public static string PlacedName( string project ) => project switch
	{
		"Sbox/Sbox.csproj" => "frtbox",
		"SboxDev/Sbox-Dev.csproj" => "frtbox-dev",
		"StandaloneTest/Sbox-Launcher.csproj" => "frtbox-launcher",
		"SboxServer/Sbox-Server.csproj" => "frtbox-server",
		_ => "benchmark"
	};

	static readonly string[] BuildSettings = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json"];

	public static string Kept( string root, string placed ) => Path.Combine( root, "engine", "bin", "launchers", Path.GetFileName( placed ) );

	public static void Place( string root, string published, string placed )
	{
		Keep( root, published );
		Mirror( Kept( root, placed ), placed );
	}

	public static string Keep( string root, string published )
	{
		var kept = Kept( root, published );
		Directory.CreateDirectory( Path.GetDirectoryName( kept ) );
		CopyOver( published, kept );
		return kept;
	}

	public static void Restore( string root, string placed ) => Mirror( Kept( root, placed ), placed );

	public static void Mirror( string from, string to )
	{
		var source = new FileInfo( from );
		var there = new FileInfo( to );
		if ( !there.Exists || there.Length != source.Length || there.LastWriteTimeUtc != source.LastWriteTimeUtc )
			CopyOver( from, to );
	}

	// A new file, never a write into the old one, which may be a hard link to a build's apphost
	static void CopyOver( string from, string to )
	{
		File.Delete( to );
		File.Copy( from, to );
	}

	public static string StaleBecause( string root, string projectFile, string placed )
	{
		var kept = Kept( root, placed );
		if ( !File.Exists( kept ) ) return $"{Path.GetFileName( placed )} hasn't been published";
		var built = File.GetLastWriteTimeUtc( kept );

		string Newer( string file ) => File.Exists( file ) && File.GetLastWriteTimeUtc( file ) > built ? Normalize( Path.GetRelativePath( root, file ) ) : null;

		// A build tool that publishes them differently publishes them again
		if ( Newer( typeof( Launchers ).Assembly.Location ) is not null ) return "the build tool changed";

		var project = ReadProject( root, projectFile );
		var folder = Path.Combine( root, project.Folder );
		foreach ( var file in Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ) )
		{
			var relative = Path.GetRelativePath( folder, file ).Replace( '\\', '/' );
			if ( relative.StartsWith( "bin/" ) || relative.StartsWith( "obj/" ) || relative.Contains( "/bin/" ) || relative.Contains( "/obj/" ) ) continue;
			if ( Newer( file ) is { } changed ) return $"{changed} changed";
		}

		foreach ( var input in project.Inputs )
		{
			var path = Path.Combine( root, input );
			var files = input.EndsWith( '/' ) ? (Directory.Exists( path ) ? Directory.EnumerateFiles( path, "*", SearchOption.AllDirectories ) : []) : [path];
			if ( files.Select( Newer ).FirstOrDefault( x => x is not null ) is { } changed ) return $"{changed} changed";
		}

		foreach ( var setting in BuildSettings )
		{
			foreach ( var dir in new[] { root, Path.Combine( root, "engine" ) } )
				if ( Newer( Path.Combine( dir, setting ) ) is { } changed ) return $"{changed} changed";
		}

		foreach ( var reference in project.References )
		{
			var name = Path.GetFileNameWithoutExtension( reference );
			// obj/Release/ref, or obj/Release/<framework>/ref for a project that names its framework in its output paths
			var obj = Path.Combine( root, Path.GetDirectoryName( reference ) ?? "", "obj", "Release" );
			var api = new[] { obj }.Concat( Directory.Exists( obj ) ? Directory.EnumerateDirectories( obj ) : [] )
				.Select( x => Path.Combine( x, "ref", $"{name}.dll" ) ).FirstOrDefault( File.Exists );
			if ( api is null ) return $"{name}'s reference assembly isn't built";
			if ( Newer( api ) is not null ) return $"{name}'s public API changed";
		}

		return null;
	}

	static string Normalize( string path ) => path.Replace( '\\', '/' ).TrimStart( '/' );

	sealed record Project( string Folder, List<string> References, List<string> Inputs );

	static Project ReadProject( string root, string projectFile )
	{
		var folder = Normalize( Path.GetDirectoryName( projectFile ) ?? "" ) + "/";
		var references = new List<string>();
		var inputs = new List<string>();
		System.Xml.Linq.XDocument doc;
		try { doc = System.Xml.Linq.XDocument.Load( Path.Combine( root, projectFile ) ); }
		catch ( Exception e ) when ( e is IOException or System.Xml.XmlException or UnauthorizedAccessException ) { return new( folder, references, inputs ); }

		foreach ( var element in doc.Descendants() )
		{
			var include = (string)element.Attribute( element.Name.LocalName == "Import" ? "Project" : "Include" );
			if ( string.IsNullOrWhiteSpace( include ) || include.Contains( "$(" ) || include.Contains( "@(" ) || include.Contains( "%(" ) ) continue;

			foreach ( var part in include.Split( ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
			{
				var wildcard = part.IndexOfAny( ['*', '?'] );
				var resolved = Resolve( folder, wildcard < 0 ? part : part[..wildcard] );
				if ( resolved is null ) continue;
				if ( wildcard >= 0 ) resolved = resolved.Contains( '/' ) ? resolved[..(resolved.LastIndexOf( '/' ) + 1)] : "";

				if ( element.Name.LocalName == "ProjectReference" ) references.Add( resolved );
				else if ( !resolved.StartsWith( folder, StringComparison.OrdinalIgnoreCase ) ) inputs.Add( resolved );
			}
		}
		return new( folder, references, inputs );
	}

	static string Resolve( string folder, string relative )
	{
		if ( Path.IsPathRooted( relative ) || relative.Contains( ':' ) ) return null;
		var parts = new List<string>( folder.TrimEnd( '/' ).Split( '/', StringSplitOptions.RemoveEmptyEntries ) );
		foreach ( var part in Normalize( relative ).Split( '/' ) )
		{
			if ( part is "" or "." ) continue;
			if ( part == ".." )
			{
				if ( parts.Count == 0 ) return null;
				parts.RemoveAt( parts.Count - 1 );
			}
			else parts.Add( part );
		}
		var path = string.Join( '/', parts );
		return relative.EndsWith( '/' ) || relative.EndsWith( '\\' ) ? path + "/" : path;
	}
}

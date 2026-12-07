namespace Frtbox.Assets.Paths;

public static class AssetPath
{
	public static string Normalize( string path )
	{
		var span = path.AsSpan().Trim();
		if ( span.IsEmpty ) return "";

		bool clean = !span.Contains( '\\' ) && !span.Contains( "//", StringComparison.Ordinal ) && span[0] != '/' && !span.StartsWith( "./" )
			&& !span.Contains( "/./", StringComparison.Ordinal ) && !span.Contains( "..", StringComparison.Ordinal ) && !span.EndsWith( "/." );
		string result;
		if ( clean ) result = span.ToString();
		else
		{
			var parts = new List<string>();
			foreach ( var part in span.ToString().Replace( '\\', '/' ).Split( '/', StringSplitOptions.RemoveEmptyEntries ) )
			{
				if ( part == "." ) continue;
				if ( part == ".." && parts.Count > 0 && parts[^1] != ".." ) parts.RemoveAt( parts.Count - 1 );
				else parts.Add( part );
			}
			result = string.Join( '/', parts );
		}

		return StripCompiledSuffix( result );
	}

	public static bool EscapesRoot( string normalizedPath ) => normalizedPath == ".." || normalizedPath.StartsWith( "../", StringComparison.Ordinal );

	public static bool IsCompiled( string path ) => StripCompiledSuffix( path ).Length != path.Length;

	public static string StripCompiledSuffix( string path )
	{
		if ( path.Length > 2 && path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) )
		{
			int dot = path.LastIndexOf( '.' );
			int slash = path.LastIndexOf( '/' );
			if ( dot > slash && dot < path.Length - 3 ) return path[..^2];
		}

		return path;
	}

	public static string Extension( string path )
	{
		int dot = path.LastIndexOf( '.' );
		int slash = Math.Max( path.LastIndexOf( '/' ), path.LastIndexOf( '\\' ) );
		return dot > slash && dot < path.Length - 1 ? path[(dot + 1)..].ToLowerInvariant() : "";
	}

	public static string Key( string path ) => Normalize( path ).ToLowerInvariant();

	public static string ChangeExtension( string path, string extension )
	{
		int dot = path.LastIndexOf( '.' );
		int slash = path.LastIndexOf( '/' );
		var stem = dot > slash ? path[..dot] : path;
		return extension.Length == 0 ? stem : $"{stem}.{extension.TrimStart( '.' )}";
	}

	public static string Directory( string path )
	{
		int slash = path.LastIndexOf( '/' );
		return slash < 0 ? "" : path[..slash];
	}

	public static string Combine( string directory, string path ) => directory.Length == 0 ? Normalize( path ) : Normalize( $"{directory}/{path}" );

	// A sound reference names a .vsnd, which is compiled from an audio file.
	public static IReadOnlyList<string> SourceCandidates( string normalizedPath )
	{
		return Extension( normalizedPath ) switch
		{
			"vsnd" => [normalizedPath, ChangeExtension( normalizedPath, "wav" ), ChangeExtension( normalizedPath, "mp3" ), ChangeExtension( normalizedPath, "ogg" ), ChangeExtension( normalizedPath, "flac" )],
			// Old materials name the VFX shader by its compiled name.
			"vfx" => [ChangeExtension( normalizedPath, "shader" ), normalizedPath],
			_ => [normalizedPath],
		};
	}

	static readonly HashSet<string> ImageExtensions = ["png", "tga", "jpg", "jpeg", "psd", "exr", "hdr", "pfm", "bmp", "tif", "tiff", "gif", "webp", "svg"];
	static readonly HashSet<string> MeshExtensions = ["fbx", "obj", "dmx", "smd", "gltf", "glb", "dae", "blend"];
	static readonly HashSet<string> AudioExtensions = ["wav", "mp3", "ogg", "flac"];

	public static bool IsImage( string path ) => ImageExtensions.Contains( Extension( path ) );
	public static bool IsMesh( string path ) => MeshExtensions.Contains( Extension( path ) );
	public static bool IsAudio( string path ) => AudioExtensions.Contains( Extension( path ) );

	static readonly HashSet<string> ResourceExtensions =
	[
		"vmdl", "vmdl_prefab", "vmat", "vtex", "vsnd", "vpcf", "vanmgrph", "vanim", "vmap", "vsndevts", "vsndstck", "vpost", "vrman",
		"shader", "shdrgrph", "shdrfunc", "sound", "sndscape", "surface", "decal", "prefab", "scene", "clothing", "sprite", "rtex",
		"tmat", "terrain", "clutter", "navarea", "navlink", "movie", "skel", "anim", "ag", "vfx",
		.. ImageExtensions, .. MeshExtensions, .. AudioExtensions,
	];

	public static bool LooksLikeResourcePath( string text ) =>
		LooksLikePath( text ) && ResourceExtensions.Contains( Extension( StripCompiledSuffix( text.Trim() ) ) );

	public static bool LooksLikePath( string text ) =>
		text.Length >= 3 && text.Length <= 400 && text.AsSpan().IndexOfAny( "\n\r\t\"<>|*?" ) < 0 && !text.Contains( "://", StringComparison.Ordinal );
}

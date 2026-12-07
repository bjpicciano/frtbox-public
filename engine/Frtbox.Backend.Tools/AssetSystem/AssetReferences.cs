using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Frtbox.Assets;
using Frtbox.Assets.KeyValues;
using Frtbox.Assets.Materials;
using Frtbox.Assets.Models;
using Frtbox.Assets.Paths;
using Frtbox.Assets.Redirects;
using Frtbox.Assets.Resources;
using Frtbox.Assets.Textures;

namespace Frtbox.Backend.Tools.AssetSystem;

internal sealed class AssetReferences
{
	public static readonly AssetReferences None = new();

	public List<string> Assets { get; } = [];

	public List<string> InputFiles { get; } = [];

	public List<string> Unresolved { get; } = [];

	// Every extension the read looked a type up by: a game resource type added later changes only a read that looked up its extension
	public HashSet<string> Extensions { get; private init; } = new( StringComparer.OrdinalIgnoreCase );

	// Unknown formats, unreadable files and parse errors give what was read, so a broken asset still shows in the browser.
	public static AssetReferences Read( AssetFile asset, AssetRoots roots, AssetRedirectTable redirects )
	{
		if ( !asset.Type.IsResource || !asset.SourceExists ) return None;

		var extensions = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		SourceAsset source;
		try
		{
			source = Parse( asset, roots, extensions );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or KVParseException or FormatException or InvalidOperationException )
		{
			return None;
		}

		if ( source is null ) return None;

		var result = new AssetReferences { Extensions = extensions };
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		foreach ( var reference in source.References )
		{
			var path = AssetPath.StripCompiledSuffix( reference.NormalizedPath );
			if ( path.Length == 0 || !seen.Add( path ) ) continue;
			Record( extensions, AssetPath.Extension( path ) );

			var resolution = reference.Resolve( roots );
			var isResource = AssetTypes.ForPath( path ) is { IsResource: true };

			if ( resolution is { Found: true, FullPath: { } full } )
			{
				(isResource ? result.Assets : result.InputFiles).Add( full );
				continue;
			}

			// A core path the engine serves from a stand-in (redirects): the dependency is on the stand-in
			if ( redirects.Resolve( path, roots ) is { } redirect )
			{
				if ( roots.Resolve( redirect.SourcePath ) is { Found: true, FullPath: { } standIn } ) result.Assets.Add( standIn );
				continue;
			}

			if ( resolution.Status != AssetResolutionStatus.Empty ) result.Unresolved.Add( reference.Path );
		}

		return result;
	}

	static SourceAsset Parse( AssetFile asset, AssetRoots roots, HashSet<string> extensions )
	{
		var full = asset.AbsolutePath;
		var resourcePath = asset.RelativePath;

		switch ( asset.Type.Extension.ToLowerInvariant() )
		{
			case "vmdl":
				return new ModelDocReader( roots ).ReadFile( full, resourcePath );

			case "vmat":
				return MaterialReader.ReadFile( full, resourcePath );

			case "vtex":
				return TextureReader.ReadFile( full, resourcePath );

			default:
				if ( !asset.Type.ContentIsText && !asset.Type.IsGameResource && !IsText( full ) ) return null;
				return ResourceReader.ReadFile( full, resourcePath, extension =>
				{
					Record( extensions, extension );
					return IsGameResourceExtension( extension );
				} );
		}
	}

	// As ForExtension looks it up (a compiled file's names its source's type), and only what could name a type: a scene's numbers ("0.7071068") reach the reader as dotted strings too
	static void Record( HashSet<string> extensions, string extension )
	{
		if ( extension.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) extension = extension[..^2];
		if ( extension.Length == 0 || !char.IsAsciiLetter( extension[0] ) ) return;
		foreach ( var c in extension )
			if ( !char.IsAsciiLetterOrDigit( c ) && c != '_' ) return;
		extensions.Add( extension );
	}

	static bool IsGameResourceExtension( string extension ) => AssetTypes.ForExtension( extension ) is { IsGameResource: true };

	static bool IsText( string path )
	{
		var extension = AssetPath.Extension( path );
		if ( extension is "shader" or "vmap" or "hlsl" or "fxc" ) return false;

		Span<byte> head = stackalloc byte[64];
		using var stream = File.OpenRead( path );
		int n = stream.Read( head );
		for ( int i = 0; i < n; i++ )
		{
			if ( head[i] == 0 ) return false;
		}

		return true;
	}
}

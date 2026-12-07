using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Frtbox.Backend.Resources;

internal sealed class TextureFactory : IResourceFactory
{
	public ResourceEntry Create( string path, Guid guid )
	{
		if ( path.Length == 0 ) return null;
		var source = Content.AssetPaths.Source( path );
		var full = Importers.Current?.Resolve( source );
		if ( full is null && ResourcesModule.Content?.HasGenerated( source ) != true )
		{
			Unbaked( source );
			return null;
		}
		return new TextureEntry( source, guid, full is null ? ResourcesModule.Content.GeneratedInputs( source ) : [full] );
	}

	static readonly ConcurrentDictionary<string, byte> unbaked = new( StringComparer.OrdinalIgnoreCase );

	// A scene's bake folder names a texture that isn't here: s&box's bakes are compiled only, and compiled files are never read. Said once per scene and kind of bake
	static void Unbaked( string path )
	{
		var folder = path.IndexOf( "_scene_data/", StringComparison.OrdinalIgnoreCase );
		if ( folder < 0 ) return;
		var scene = path[..folder];
		var kind = path[(folder + "_scene_data/".Length)..].Split( '/' )[0].ToLowerInvariant();
		var said = kind switch
		{
			"envmap" or "ddgi" => "baked envmap probes or indirect light volumes aren't here, and compiled bakes are never read. Bake them again in the editor",
			"lightmaps" => "baked lightmap isn't here, and compiled bakes are never read. A lightmap isn't saved here: baked in the editor, it lights the scene until it closes",
			_ => "baked data isn't here, and compiled bakes are never read",
		};
		if ( unbaked.TryAdd( $"{scene}|{said}", 0 ) ) Runtime.Log( $"{scene}.scene's {said}" );
	}
}

internal sealed class TextureEntry( string path, Guid guid, IReadOnlyCollection<string> sources ) : ResourceEntry( ResourceKind.Texture, path, guid )
{
	readonly TextureName texture = new( path );

	public override INativeResource Resource => texture;

	public override IReadOnlyCollection<string> Sources => sources;
}

internal sealed class TextureName( string path ) : NativeResource
{
	public string Path { get; } = path;
}

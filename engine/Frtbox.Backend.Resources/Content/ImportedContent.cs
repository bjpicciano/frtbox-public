#nullable enable
using N = System.Numerics;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Borealis.Content;
using Borealis.Gpu;
using Borealis.Vulkan;
using Borealis.Source2;
using Borealis.Source2.Materials;
using Borealis.Source2.Models;
using Frtbox.Import;
using Frtbox.Import.Cache;
using Frtbox.Import.Models;
using Frtbox.Import.Textures;

namespace Frtbox.Backend.Resources.Content;

// Nothing compiled is read: every model, material and texture comes from its source files.
internal sealed class ImportedContent : IContentSource
{
	readonly Func<AssetImporter?> importer;
	readonly MaterialFiles materials;
	readonly ConcurrentDictionary<string, string> generated = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, byte> reported = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, TextureFile> described = new( StringComparer.OrdinalIgnoreCase );
	readonly Action<string> log;

	public int Models, Materials, Textures, Fallbacks;

	public ImportedContent( Func<AssetImporter?> importer, Action<string> log )
	{
		this.importer = importer;
		this.log = log;
		materials = new MaterialFiles( path => importer()?.Resolve( path ) );
	}

	void Report( string key, string message )
	{
		Interlocked.Increment( ref Fallbacks );
		if ( reported.TryAdd( key, 0 ) ) log( message );
	}

	public ModelFile? LoadModel( string path )
	{
		var source = AssetPaths.Source( path );
		if ( importer() is not { } import || import.Resolve( source ) is null ) return null;
		var data = import.Model( source, ModelParts.All );
		if ( data.IsError || data.Incomplete ) Report( source, $"model {source}: {data.Warnings.FirstOrDefault()}" );
		if ( !data.HasRenderGeometry ) return null;
		Interlocked.Increment( ref Models );
		return ModelFiles.Build( data );
	}

	public bool HasGenerated( string path ) => generated.ContainsKey( AssetPaths.Source( path ) );

	public IReadOnlyList<string> GeneratedTextures => [.. generated.Keys];

	public IReadOnlyList<string> GeneratedInputs( string path ) =>
		generated.TryGetValue( AssetPaths.Source( path ), out var definition ) ? [.. materials.InputFiles( definition )] : [];

	public IReadOnlyList<string> MissingGeneratedInputs( string path ) =>
		generated.TryGetValue( AssetPaths.Source( path ), out var definition ) ? [.. materials.MissingInputFiles( definition )] : [];

	readonly ConcurrentDictionary<string, byte> warmed = new( StringComparer.OrdinalIgnoreCase );
	volatile bool stopWarming;

	public void StopWarming() => stopWarming = true;

	// A game's materials' shaders, read on other threads while it loads rather than on the main thread when its scene first draws them
	public void WarmMaterials( IEnumerable<string> folders )
	{
		foreach ( var folder in folders )
		{
			if ( stopWarming || !Directory.Exists( folder ) || !warmed.TryAdd( folder, 0 ) ) continue;
			System.Threading.Tasks.Task.Run( () =>
			{
				try
				{
					foreach ( var file in Directory.EnumerateFiles( folder, "*.vmat", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true } ) )
					{
						if ( stopWarming ) return;
						try { materials.Warm( file ); }
						catch ( Exception e ) when ( e is not OutOfMemoryException ) { }
					}
				}
				catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
			} );
		}
	}

	public MaterialFile? LoadMaterial( string path )
	{
		var source = AssetPaths.Source( path );
		MaterialFiles.Result? result;
		try { result = materials.Build( path ); }
		catch ( Exception e ) when ( e is not OutOfMemoryException )
		{
			failedShaders.TryRemove( source, out _ );
			Report( source, $"material {source} couldn't be compiled ({e.GetType().Name}: {e.Message}); using the error material" );
			return new MaterialFile { Name = source, Shader = MaterialFiles.ErrorShader };
		}
		if ( result is null ) return null;
		if ( result.FailedShader is { } shader ) failedShaders[source] = shader;
		else failedShaders.TryRemove( source, out _ );
		foreach ( var texture in result.Generated ) generated[texture.Path] = texture.Definition;
		foreach ( var warning in result.Warnings ) Report( result.File.Name, $"material {warning}" );
		Interlocked.Increment( ref Materials );
		return result.File;
	}

	readonly ConcurrentDictionary<string, string> failedShaders = new( StringComparer.OrdinalIgnoreCase );

	public string? FailedShader( string path ) => failedShaders.TryGetValue( AssetPaths.Source( path ), out var shader ) ? shader : null;

	public TextureFile? LoadTexture( string path, int topMip )
	{
		var source = AssetPaths.Source( path );
		if ( importer() is not { } import ) return null;
		TextureFile? file;
		if ( generated.TryGetValue( source, out var definition ) ) file = Generated( import, source, definition, tail: topMip == TextureFile.Tail );
		else if ( import.Resolve( source ) is null ) return null;
		else file = FromData( import.Texture( source, new TextureImportSettings() ), source );
		if ( file is null ) return null;
		Interlocked.Increment( ref Textures );
		described[source] = Trimmed( file, file.Mips - 1 );
		return topMip == 0 ? file : Trimmed( file, topMip == TextureFile.Tail ? file.TailTop : topMip );
	}

	public TextureFile? DescribeTexture( string path )
	{
		var source = AssetPaths.Source( path );
		if ( described.TryGetValue( source, out var known ) ) return known;
		return LoadTexture( source, TextureFile.Tail ) is null ? null : described.GetValueOrDefault( source );
	}

	public void ForgetDescriptions()
	{
		described.Clear();
		materials.ForgetAhead();
	}

	public void BuildMaterialAhead( string path ) => materials.BuildAhead( path );

	public void ForgetMaterialsAhead() => materials.ForgetAhead();

	// A model's materials, built once its file is read rather than on the main thread when its scene first draws it
	public void BuildMaterialsAhead( Frtbox.Import.Models.ModelData model )
	{
		foreach ( var mesh in model.Meshes )
		{
			// Not its skins': few are ever drawn
			foreach ( var surface in mesh.Surfaces ) ResourceLibrary.Prefetch( ResourceKind.Material, surface.Material );
		}
	}

	// A streamed texture asks for its tail first and its finer mips later: the tail has an entry of its own, so the first read isn't of every mip
	TextureFile Generated( AssetImporter import, string path, string definitionText, bool tail )
	{
		var definition = VtexDefinition.Parse( definitionText );
		var parts = new List<string> { definitionText, ImportCache.CodeOf( typeof( TextureComposer ).Assembly ) };
		foreach ( var input in definition.Inputs )
			if ( TextureComposer.Constant( input.File ) is null && import.Resolve( input.File ) is { } full )
				parts.Add( ImportCache.HashFile( import.Cache, full ) );
		var compress = BlockCompression.Available;
		parts.Add( compress ? "bc7" : "uncompressed" );
		var key = ImportCache.Key( "generated-texture", [.. parts] );
		var tailKey = ImportCache.Key( "generated-texture-tail", [.. parts] );
		if ( tail && import.Cache is { } tails && tails.TryRead( tailKey, ReadComposed, out var small ) ) return ToFile( small, path );
		if ( import.Cache is { } cache && cache.TryRead( key, ReadComposed, out var cached ) )
		{
			var file = ToFile( cached, path );
			if ( tail ) WriteTail( cache, tailKey, cached, file.TailTop );
			return file;
		}

		var warnings = new List<string>();
		var unread = false;
		var composed = ImportThreads.Run( () =>
		{
			var made = TextureComposer.Compose( definition, file => Image( import, file, warnings, () => unread = true ), warnings );
			return compress ? Compressed( made ) : made;
		} );
		foreach ( var warning in warnings ) Report( $"{path}|{warning}", $"texture {path}: {warning}" );
		// An input there that couldn't be read stands in as white, which isn't what its bytes in the key make: kept, it would be served until they change (an export's cache, for good)
		var made = ToFile( composed, path );
		if ( !unread && import.Cache is { } store )
		{
			// Block-compressed mips hardly deflate, and inflating them would be most of reading one
			store.Write( key, w => WriteComposed( w, composed ), compress: composed.Format is not (Format.BC7Srgb or Format.BC7Unorm) );
			WriteTail( store, tailKey, composed, made.TailTop );
		}
		return made;
	}

	// The mips finer than the tail are written empty
	static void WriteTail( ImportCache cache, string key, TextureComposer.Composed c, int tailTop )
	{
		var mips = new byte[c.Mips.Length][];
		for ( int m = 0; m < mips.Length; m++ ) mips[m] = m < tailTop ? Array.Empty<byte>() : c.Mips[m];
		cache.Write( key, w => WriteComposed( w, c with { Mips = mips } ) );
	}

	static ImagePixels? Image( AssetImporter import, string file, List<string> warnings, Action unread )
	{
		try
		{
			var (full, _) = import.ResolveWithReason( file );
			if ( full is null ) return null;
			var extension = Path.GetExtension( full ).TrimStart( '.' ).ToLowerInvariant();
			var bytes = File.ReadAllBytes( full );
			Frtbox.Assets.Paths.GitLfsPointerException.ThrowIfPointer( bytes, full );
			if ( ImageHeader.Refusal( bytes, extension ) is not null ) return null;
			return TextureImporter.Decode( bytes, extension );
		}
		catch ( Exception e ) when ( e is IOException or InvalidDataException or UnauthorizedAccessException or DllNotFoundException )
		{
			if ( e is Frtbox.Assets.Paths.GitLfsPointerException ) lock ( warnings ) warnings.Add( e.Message );
			unread();
			return null;
		}
	}

	// BC7 as the texture compiler compresses: perceptual weights for sRGB colour, uniform for data; float and cube textures stay uncompressed.
	static TextureComposer.Composed Compressed( TextureComposer.Composed c )
	{
		if ( c.Faces != 1 || c.Format is not (Format.RGBA8Srgb or Format.RGBA8Unorm) ) return c;
		var srgb = c.Format == Format.RGBA8Srgb;
		var mips = new byte[c.Mips.Length][];
		int w = c.Width, h = c.Height;
		for ( int m = 0; m < mips.Length; m++ )
		{
			mips[m] = BlockCompression.EncodeBc7( c.Mips[m], w, h, perceptual: srgb );
			w = Math.Max( w >> 1, 1 );
			h = Math.Max( h >> 1, 1 );
		}
		return c with { Format = srgb ? Format.BC7Srgb : Format.BC7Unorm, Mips = mips };
	}

	static TextureFile ToFile( TextureComposer.Composed c, string path )
	{
		int top = 0;
		while ( top < c.Mips.Length - 1 && c.Mips[top].Length == 0 ) top++;
		var mips = c.Mips;
		if ( top > 0 )
		{
			mips = new byte[c.Mips.Length][];
			for ( int m = top; m < mips.Length; m++ ) mips[m] = c.Mips[m];
		}
		return TextureFile.FromMips( c.Width, c.Height, c.Format, mips, c.Faces == 6 ? TextureDimension.TextureCube : TextureDimension.Texture2D, slices: c.Faces, topMip: top, source: path );
	}

	TextureFile? FromData( TextureData data, string path )
	{
		if ( data.IsError ) Report( path, $"texture {data.Warnings.FirstOrDefault()}" );
		if ( data.Layers.Count == 0 ) return null;
		var format = data.Format switch
		{
			TextureFormat.Rgba16Float => Format.RGBA16Float,
			TextureFormat.Rgba32Float => Format.RGBA32Float,
			TextureFormat.Bc7 => data.Kind == TextureKind.Color ? Format.BC7Srgb : Format.BC7Unorm,
			TextureFormat.Bc6h => Format.BC6HUfloat,
			_ => data.Kind == TextureKind.Color ? Format.RGBA8Srgb : Format.RGBA8Unorm,
		};
		var mips = new byte[data.MipCount][];
		for ( int m = 0; m < mips.Length; m++ )
		{
			int offset = data.MipOffset( m ), size = data.MipBytes( m );
			mips[m] = new byte[size * data.Layers.Count];
			for ( int layer = 0; layer < data.Layers.Count; layer++ ) Buffer.BlockCopy( data.Layers[layer], offset, mips[m], layer * size, size );
		}
		var dimension = data.IsCube ? TextureDimension.TextureCube : data.Depth > 1 ? TextureDimension.Texture3D : TextureDimension.Texture2D;
		return TextureFile.FromMips( data.Width, data.Height, format, mips, dimension, data.Depth, data.Layers.Count, source: path, sheet: SheetOf( data ) );
	}

	// A texture file gives its frames no time. Particles play a sequence by fractions of its length, so the rate shows only in Texture.GetSequenceLength.
	const float SheetFrameTime = 1f / 30;

	static TextureSheet? SheetOf( TextureData data )
	{
		if ( data.Sequences.Count == 0 ) return null;
		var sequences = new TextureSheet.Sequence[data.Sequences.Count];
		for ( int s = 0; s < sequences.Length; s++ )
		{
			var frames = data.Sequences[s].Frames.Select( rect => new TextureSheet.Frame( SheetFrameTime, [new TextureSheet.Image( rect, rect )] ) ).ToArray();
			sequences[s] = new TextureSheet.Sequence( s, !data.Sequences[s].Loop, false, SheetFrameTime * frames.Length, frames );
		}

		return new TextureSheet( sequences );
	}

	static TextureFile Trimmed( TextureFile file, int topMip )
	{
		topMip = Math.Clamp( topMip, 0, file.Mips - 1 );
		if ( topMip == 0 ) return file;
		var mips = new byte[file.Mips][];
		for ( int m = topMip; m < file.Mips; m++ ) mips[m] = file.Mip( m ).ToArray();
		return TextureFile.FromMips( file.Width, file.Height, file.Format, mips, file.Dimension, file.Depth, file.Slices, topMip, file.Source, file.Sheet );
	}

	static void WriteComposed( BinaryWriter w, TextureComposer.Composed c )
	{
		w.Write( c.Width );
		w.Write( c.Height );
		w.Write( (int)c.Format );
		w.Write( c.Faces );
		w.Write( c.Mips.Length );
		foreach ( var mip in c.Mips )
		{
			w.Write( mip.Length );
			w.Write( mip );
		}
	}

	static TextureComposer.Composed ReadComposed( BinaryReader r )
	{
		int width = r.ReadInt32(), height = r.ReadInt32();
		var format = (Format)r.ReadInt32();
		int faces = r.ReadInt32(), count = r.ReadInt32();
		if ( width < 1 || height < 1 || faces is not (1 or 6) || count is < 1 or > 16 ) throw new InvalidDataException( "bad composed texture" );
		var mips = new byte[count][];
		for ( int m = 0; m < count; m++ )
		{
			int length = r.ReadInt32();
			if ( length < 0 || length > r.BaseStream.Length - r.BaseStream.Position ) throw new InvalidDataException( "bad mip length" );
			mips[m] = r.ReadBytes( length );
		}
		return new TextureComposer.Composed( width, height, format, faces, mips );
	}
}

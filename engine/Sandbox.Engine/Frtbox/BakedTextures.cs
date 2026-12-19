using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace Sandbox;

// A bake is saved as a DDS beside a source .vtex naming it: DDS keeps float formats, cube faces, volume slices and the bake's own mips as they are, which no image the texture importer otherwise reads does
internal static class TextureBakes
{
	static readonly int[] SavedFaceOf = [1, 0, 3, 2, 5, 4];

	// Cube faces are turned as SaveToVtex documents: rendered for sampling with an inverted scale, saved for sampling as they are.
	// A 2D texture asked for as BC7 is saved as BC7; asked for any other format, as its own, 8 bits or half floats
	internal static byte[] SaveToDds( this Texture texture, ImageFormat? requested = null )
	{
		var desc = texture.Desc;
		if ( desc.IsArray ) throw new NotSupportedException( "A texture array can't be saved as a bake" );

		var volume = desc.m_nFlags.HasFlag( NativeEngine.RuntimeTextureSpecificationFlags.TSPEC_VOLUME_TEXTURE );
		var hdr = texture.ImageFormat is ImageFormat.RGBA16161616F or ImageFormat.RGBA32323232F or ImageFormat.RGB323232F or ImageFormat.R32F or ImageFormat.RG1616F or ImageFormat.RG3232F or ImageFormat.R16F or ImageFormat.I16F or ImageFormat.R11G11B10F or ImageFormat.BC6H;
		var format = hdr ? ImageFormat.RGBA16161616F : ImageFormat.RGBA8888;
		int width = desc.m_nWidth, height = desc.m_nHeight, depth = volume ? Math.Max( 1, (int)desc.m_nDepth ) : 1, mips = Math.Max( 1, texture.Mips );

		if ( requested == ImageFormat.BC7 && !desc.IsCube && !volume && SaveToBc7( texture, width, height, mips ) is { } compressed ) return compressed;

		using var data = new MemoryStream();
		data.Write( Dds.Header( width, height, depth, mips, desc.IsCube, format ) );

		for ( int face = 0; face < (desc.IsCube ? 6 : 1); face++ )
		{
			for ( int mip = 0; mip < mips; mip++ )
			{
				int w = Math.Max( 1, width >> mip ), h = Math.Max( 1, height >> mip );
				var slice = new byte[TextureDataSize.GetBytes( w, h, 1, 1, format )];
				if ( desc.IsCube )
				{
					var source = SavedFaceOf[face];
					texture.GetPixels( (0, 0, w, h), source, mip, slice.AsSpan(), format );
					Flip( slice, w, h, hdr ? 8 : 4, vertical: source is not (2 or 3) );
					data.Write( slice );
					continue;
				}

				for ( int z = 0; z < Math.Max( 1, depth >> mip ); z++ )
				{
					texture.GetPixels( (0, 0, w, h), z, mip, slice.AsSpan(), format );
					data.Write( slice );
				}
			}
		}

		var saved = data.ToArray();
		BakedTextures.Saved( saved, desc.IsCube ? "CUBE" : volume ? "3D" : "2D", format );
		return saved;
	}

	// Null without an encoder
	[System.Diagnostics.CodeAnalysis.SuppressMessage( "Reliability", "CA2000", Justification = "Each bitmap is disposed by its using scope on every loop iteration, including the early return." )]
	static byte[] SaveToBc7( Texture texture, int width, int height, int mips )
	{
		using var data = new MemoryStream();
		data.Write( Dds.Header( width, height, 1, mips, false, ImageFormat.BC7 ) );
		for ( int mip = 0; mip < mips; mip++ )
		{
			int w = Math.Max( 1, width >> mip ), h = Math.Max( 1, height >> mip );
			var pixels = new byte[TextureDataSize.GetBytes( w, h, 1, 1, ImageFormat.RGBA8888 )];
			texture.GetPixels( (0, 0, w, h), 0, mip, pixels.AsSpan(), ImageFormat.RGBA8888 );
			using var bitmap = new Bitmap( w, h );
			bitmap.SetPixelData( pixels, texture.Flags.HasFlag( TextureFlags.PremultipliedAlpha ) );
			if ( bitmap.ToFormat( ImageFormat.BC7 ) is not { } blocks ) return null;
			data.Write( blocks );
		}

		var saved = data.ToArray();
		BakedTextures.Saved( saved, "2D", ImageFormat.BC7 );
		return saved;
	}

	static void Flip( Span<byte> pixels, int width, int height, int size, bool vertical )
	{
		var row = width * size;
		Span<byte> swap = stackalloc byte[size];
		if ( vertical )
		{
			var line = new byte[row];
			for ( int y = 0; y < height / 2; y++ )
			{
				var top = pixels.Slice( y * row, row );
				var bottom = pixels.Slice( (height - 1 - y) * row, row );
				top.CopyTo( line );
				bottom.CopyTo( top );
				line.CopyTo( bottom );
			}
			return;
		}

		for ( int y = 0; y < height; y++ )
		{
			for ( int x = 0; x < width / 2; x++ )
			{
				var left = pixels.Slice( y * row + x * size, size );
				var right = pixels.Slice( y * row + (width - 1 - x) * size, size );
				left.CopyTo( swap );
				right.CopyTo( left );
				swap.CopyTo( right );
			}
		}
	}
}

internal static class Dds
{
	public static ReadOnlySpan<byte> Magic => "DDS "u8;

	const int Float16 = 10, Unorm8 = 28, Bc7 = 98;

	// A DX10 header, which names its format and that it's a cube outright
	public static byte[] Header( int width, int height, int depth, int mips, bool cube, ImageFormat format )
	{
		var blocks = format == ImageFormat.BC7;
		var header = new byte[4 + 124 + 20];
		Magic.CopyTo( header );
		void Int( int at, int value ) => BinaryPrimitives.WriteInt32LittleEndian( header.AsSpan( at ), value );

		Int( 4, 124 );
		Int( 8, 0x1 | 0x2 | 0x4 | (blocks ? 0x80000 : 0x8) | 0x1000 | 0x20000 | (depth > 1 ? 0x800000 : 0) ); // caps, height, width, linear size or pitch, pixel format, mip count, depth
		Int( 12, height );
		Int( 16, width );
		Int( 20, blocks ? (width + 3) / 4 * ((height + 3) / 4) * 16 : width * (format == ImageFormat.RGBA16161616F ? 8 : 4) );
		Int( 24, depth );
		Int( 28, mips );
		Int( 76, 32 );
		Int( 80, 0x4 ); // four CC
		"DX10"u8.CopyTo( header.AsSpan( 84 ) );
		Int( 108, 0x1000 | 0x8 | (mips > 1 ? 0x400000 : 0) ); // texture, complex, mipmap
		Int( 112, cube ? 0xFE00 : depth > 1 ? 0x200000 : 0 );
		Int( 128, blocks ? Bc7 : format == ImageFormat.RGBA16161616F ? Float16 : Unorm8 );
		Int( 132, depth > 1 ? 4 : 3 ); // texture 3D or 2D
		Int( 136, cube ? 0x4 : 0 );
		Int( 140, 1 );
		return header;
	}
}

internal static class BakedTextures
{
	sealed record Bake( string Type, ImageFormat Format );

	// What SaveToDds made, until it's written: no other bytes are taken for a bake
	static readonly ConditionalWeakTable<byte[], Bake> saved = new();

	internal static void Saved( byte[] dds, string type, ImageFormat format ) => saved.AddOrUpdate( dds, new Bake( type, format ) );

	static int refused;

	// A bake's x.vtex_c is written as its source: x.dds, and x.vtex naming it. Nothing else is written by a compiled texture's
	// name, since none is read: a game's or a host's file by such a name is skipped, said once, rather than thrown at its writer
	internal static bool WriteSource( BaseFileSystem fs, string path, byte[] contents )
	{
		if ( !path.EndsWith( ".vtex_c", StringComparison.OrdinalIgnoreCase ) ) return false;
		if ( contents is null || !saved.TryGetValue( contents, out var bake ) )
		{
			if ( Interlocked.Exchange( ref refused, 1 ) == 0 ) Log.Warning( $"{path} isn't written: a compiled texture is never read here, so none is written. Others after it are skipped without a word." );
			return true;
		}

		saved.Remove( contents );
		var source = path[..^2];
		var image = source[..^".vtex".Length] + ".dds";

		fs.WriteAllBytes( image, contents );
		fs.WriteAllText( source, new StringBuilder()
			.Append( "{\n" )
			.Append( $"\t\"Images\": [ \"{System.IO.Path.GetFileName( image )}\" ],\n" )
			.Append( "\t\"InputColorSpace\": \"Linear\",\n" )
			.Append( $"\t\"OutputFormat\": \"{bake.Format}\",\n" )
			.Append( "\t\"OutputColorSpace\": \"Linear\",\n" )
			.Append( $"\t\"OutputTypeString\": \"{bake.Type}\"\n" )
			.Append( "}\n" ).ToString() );

		lock ( rewritten )
		{
			Expire();
			rewritten[source.Replace( '\\', '/' ).TrimStart( '/' )] = Stopwatch.GetTimestamp();
		}
		return true;
	}

	// Written and not yet reloaded, by names relative to the filesystem written to. A bake reloads what it wrote within seconds;
	// one that never does (its texture let go of before it loaded) is forgotten after a minute
	static readonly Dictionary<string, long> rewritten = new( StringComparer.OrdinalIgnoreCase );

	static void Expire()
	{
		foreach ( var (name, at) in rewritten.ToList() )
			if ( Stopwatch.GetElapsedTime( at ) > TimeSpan.FromMinutes( 1 ) ) rewritten.Remove( name );
	}

	static bool TakeRewritten( string path )
	{
		lock ( rewritten )
		{
			if ( rewritten.Count == 0 ) return false;
			Expire();
			var written = rewritten.Keys.FirstOrDefault( r => path.Equals( r, StringComparison.OrdinalIgnoreCase ) || path.EndsWith( "/" + r, StringComparison.OrdinalIgnoreCase ) );
			return written is not null && rewritten.Remove( written );
		}
	}

	// A device let go of an engine texture: a bake reloading it in place, among others. What kept what it was drawn with doesn't
	// follow by itself: a volume's GPU data keeps its textures' bindless indices, and the world's copy of a file is loaded by name.
	// Never stops the release it's told of
	internal static void Released( BorealisVulkanRenderBackend backend, Texture texture )
	{
		try
		{
			var path = texture.ResourcePath;
			var rewrote = !string.IsNullOrEmpty( path ) && TakeRewritten( path );
			if ( ThreadSafe.IsMainThread ) Follow( backend, texture, path, rewrote );
			else if ( rewrote ) MainThread.Queue( () => Follow( backend, texture, path, true ) );
		}
		catch ( Exception e )
		{
			Log.Warning( $"{texture.ResourcePath} was let go of, and what draws it couldn't follow: {e.Message}" );
		}
	}

	static void Follow( BorealisVulkanRenderBackend backend, Texture texture, string path, bool rewrote )
	{
		try
		{
			foreach ( var scene in Scene.AllLive )
			{
				if ( scene.GetAll<IndirectLightVolume>().Any( v => v.IrradianceTexture == texture || v.DistanceTexture == texture || v.RelocationTexture == texture ) )
					scene.Get<DDGIVolumeSystem>()?.MarkDirty();
			}

			// Made anew at another size: what draws it asks for it again
			if ( rewrote && backend.Services.Rewritten( path ) )
			{
				foreach ( var scene in Scene.AllLive )
					foreach ( var probe in scene.GetAll<EnvmapProbe>() ) probe.Redraw( texture );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"{path} was baked again, and what draws it couldn't follow: {e.Message}" );
		}
	}
}

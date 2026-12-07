using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Frtbox.Assets.Textures;

namespace Frtbox.Import.Textures;

/// <summary>A sequence of a texture's sprite sheet: each frame's rectangle in the texture as (left, top, right, bottom) in 0..1.</summary>
public sealed record TextureSequenceFrames( bool Loop, Vector4[] Frames );

/// <summary>
/// Where a <c>.vtex</c>'s sequences are in its texture. Each sequence names an image; a texture of more than one image holds
/// them as a grid of equal cells, row by row, and a flip book divides its image's cell into its own columns and rows.
/// </summary>
public static class TextureSheetLayout
{
	/// <summary>The images the sequences name, each once, in the order they are first named.</summary>
	public static List<string> Images( IReadOnlyList<TextureSequence> sequences ) =>
		[.. sequences.Select( s => s.Source ).Where( s => s.Length > 0 ).Distinct( StringComparer.OrdinalIgnoreCase )];

	public static (int Columns, int Rows) Grid( int images )
	{
		var columns = Math.Max( 1, (int)Math.Ceiling( Math.Sqrt( images ) ) );
		return (columns, Math.Max( 1, (images + columns - 1) / columns ));
	}

	/// <summary>The sequences' frames. None for a texture that is one image shown whole: it has no sheet.</summary>
	public static IReadOnlyList<TextureSequenceFrames> Frames( IReadOnlyList<TextureSequence> sequences )
	{
		var images = Images( sequences );
		var (columns, rows) = Grid( images.Count );
		var made = new List<TextureSequenceFrames>();
		foreach ( var sequence in sequences )
		{
			var image = Math.Max( 0, images.FindIndex( i => i.Equals( sequence.Source, StringComparison.OrdinalIgnoreCase ) ) );
			var cell = new Vector4( (image % columns) / (float)columns, (image / columns) / (float)rows, 0, 0 );
			cell.Z = cell.X + 1f / columns;
			cell.W = cell.Y + 1f / rows;

			if ( !sequence.FlipBook || sequence.Columns < 1 || sequence.Rows < 1 )
			{
				made.Add( new TextureSequenceFrames( sequence.IsLooping, [cell] ) );
				continue;
			}

			var cells = sequence.Columns * sequence.Rows;
			var start = Math.Clamp( sequence.StartFrame, 0, cells - 1 );
			var frames = new Vector4[Math.Clamp( sequence.Frames, 1, cells - start )];
			float width = (cell.Z - cell.X) / sequence.Columns, height = (cell.W - cell.Y) / sequence.Rows;
			for ( int f = 0; f < frames.Length; f++ )
			{
				int column = (start + f) % sequence.Columns, row = (start + f) / sequence.Columns;
				frames[f] = new Vector4( cell.X + column * width, cell.Y + row * height, cell.X + (column + 1) * width, cell.Y + (row + 1) * height );
			}

			made.Add( new TextureSequenceFrames( sequence.IsLooping, frames ) );
		}

		return made.Count == 1 && made[0].Frames.Length == 1 ? [] : made;
	}

	/// <summary>The images as one, in <see cref="Grid"/>'s cells, each the size of the largest.</summary>
	public static ImagePixels Pack( IReadOnlyList<ImagePixels> images )
	{
		var (columns, rows) = Grid( images.Count );
		int width = images.Max( i => i.Width ), height = images.Max( i => i.Height );
		var packed = new float[columns * width * rows * height * 4];
		for ( int n = 0; n < images.Count; n++ )
		{
			var image = images[n].Width == width && images[n].Height == height ? images[n] : TextureImporter.Resize( images[n], width, height );
			var pixels = image.ToFloats();
			int left = (n % columns) * width, top = (n / columns) * height;
			for ( int y = 0; y < height; y++ )
				Array.Copy( pixels, y * width * 4, packed, ((top + y) * columns * width + left) * 4, width * 4 );
		}

		var all = ImagePixels.FromFloats( columns * width, rows * height, packed );
		return images.Any( i => i.IsFloat ) ? all : ImagePixels.FromRgba8( all.Width, all.Height, all.ToBytes() );
	}
}

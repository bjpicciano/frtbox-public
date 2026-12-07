#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Frtbox.Import;

namespace Frtbox.Backend.Resources.Content;

// An export composes its materials' textures into the cache it ships, as the game does on first drawing each: otherwise every first launch composes them, the main thread waiting on some, and a read-only install on every launch. One that fails is left for the game, as it would be without the bake
public static class MaterialTextureBake
{
	public static (int Materials, int Textures) Run( AssetImporter import, IEnumerable<string> materials, Action<string> log )
	{
		var content = new ImportedContent( () => import, log );
		var parallel = new ParallelOptions { MaxDegreeOfParallelism = ImportThreads.Max };
		int built = 0, composed = 0;
		Parallel.ForEach( materials, parallel, material => Try( material, () =>
		{
			if ( content.LoadMaterial( material ) is not null ) Interlocked.Increment( ref built );
		} ) );
		Parallel.ForEach( content.GeneratedTextures, parallel, texture => Try( texture, () =>
		{
			if ( content.LoadTexture( texture, 0 ) is not null ) Interlocked.Increment( ref composed );
		} ) );
		return (built, composed);

		void Try( string path, Action bake )
		{
			// Running out of memory too: the bake composes every texture back to back, at full size, where the game composes what it draws
			try { bake(); }
			catch ( Exception e ) { log( $"{path} isn't baked ({e.GetType().Name}: {e.Message}); the game makes it" ); }
		}
	}
}

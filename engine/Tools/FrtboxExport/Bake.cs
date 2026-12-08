using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Frtbox.Assets.Materials;
using Frtbox.Assets.Paths;
using Frtbox.Assets.Redirects;
using Frtbox.Import;
using Frtbox.Import.Cache;
using Frtbox.Import.Textures;

namespace Frtbox.Export;

// Images always ship as they are: a material's composed textures are keyed by their inputs' bytes.
static partial class Bake
{
	static readonly TimeSpan Timeout = TimeSpan.FromMinutes( 60 );

	sealed record Pass( ImportStats Stats, int Models, int Materials, int Textures, int Composed, List<string> Messages );

	// A dedicated server draws nothing, so its materials' textures aren't composed
	public static JsonObject Run( string folder, bool keepSources, bool server )
	{
		var cacheDir = ImportCache.ForExport( folder );
		if ( Directory.Exists( cacheDir ) ) Directory.Delete( cacheDir, true );
		var assets = Path.Combine( folder, "assets" );
		var mounts = AssetRoots.EngineMountOrder( folder );
		// The game mounts its menu's project before its own (Frtbox.ExportMenu), and with it any assets that has
		var menuAssets = Path.Combine( folder, "addons", "menu", "Assets" );
		if ( Directory.Exists( menuAssets ) ) mounts.Add( new AssetRoot( "menu", menuAssets ) );
		mounts.Add( new AssetRoot( "game", assets ) );
		var roots = AssetRoots.FromMountOrder( mounts );
		var redirectFile = Path.Combine( folder, "core", AssetRedirectTable.CoreFile );
		var redirects = File.Exists( redirectFile ) ? AssetRedirectTable.Load( redirectFile ) : AssetRedirectTable.Empty;

		{
			var cache = new ImportCache( cacheDir, maxBytes: long.MaxValue, log: m => Console.Error.WriteLine( $"import cache: {m}" ) );
			// The game opens it with the default cap: marked, it is never trimmed there either
			cache.MarkBaked();
			var first = Import( roots, redirects, cache, compose: !server );
			Console.WriteLine( $"import: {first.Models} models, {first.Materials} materials, {first.Textures} textures, {first.Composed} composed; {first.Stats.MeshFilesParsed} mesh files parsed, {first.Stats.TexturesProcessed} textures compressed, {first.Stats.Failures} failures" );
			var result = new JsonObject
			{
				["models"] = first.Models,
				["materials"] = first.Materials,
				["textures"] = first.Textures,
				["composedTextures"] = first.Composed,
				["meshFilesParsed"] = first.Stats.MeshFilesParsed,
				["texturesCompressed"] = first.Stats.TexturesProcessed,
				["failures"] = first.Stats.Failures,
			};
			foreach ( var message in first.Messages.Distinct().Take( 20 ) ) Console.WriteLine( $"import: {message}" );
			// Each is composed by the game on its first launch instead, so each is worth seeing
			foreach ( var message in first.Messages.Distinct().Skip( 20 ).Where( m => m.Contains( "isn't baked", StringComparison.Ordinal ) ) ) Console.WriteLine( $"import: {message}" );

			if ( !keepSources ) result["sources"] = ReplaceSources( folder, assets, roots, redirects, cache );

			// Last, so the stand-ins ReplaceSources left are what it records
			cache.WriteBakedSources();
			result["resourceGuids"] = Frtbox.Backend.Resources.ResourceGuidIndex.WriteBaked( folder );

			result["cacheBytes"] = new DirectoryInfo( cacheDir ).EnumerateFiles( "*", SearchOption.AllDirectories ).Sum( f => f.Length );
			return result;
		}
	}

	static Pass Import( AssetRoots template, AssetRedirectTable redirects, ImportCache cache, bool compose )
	{
		var roots = new AssetRoots( template.SearchOrder );
		using var importer = new AssetImporter( roots, new AssetImporterOptions { Cache = cache, Redirects = redirects } );
		var files = roots.SearchOrder.SelectMany( roots.Files ).DistinctBy( AssetPath.Key ).ToList();
		var messages = new ConcurrentBag<string>();
		int textures = 0;

		var models = files.Where( f => AssetPath.Extension( f ) == "vmdl" ).ToList();
		var modelData = Pump( Task.WhenAll( models.Select( async m =>
		{
			var data = await importer.ModelAsync( m ).ConfigureAwait( false );
			foreach ( var w in data.Warnings ) messages.Add( $"{m}: {w}" );
			return data;
		} ) ) );

		var materials = files.Where( f => AssetPath.Extension( f ) == "vmat" ).Concat( modelData.SelectMany( d => d.Materials ) ).DistinctBy( AssetPath.Key ).ToList();
		Pump( Task.WhenAll( materials.Select( async m =>
		{
			var data = await importer.MaterialAsync( m ).ConfigureAwait( false );
			foreach ( var w in data.Warnings ) messages.Add( $"{m}: {w}" );
			foreach ( var binding in data.Textures.Where( b => b.Path is not null ) )
			{
				var texture = await importer.TextureAsync( binding ).ConfigureAwait( false );
				foreach ( var w in texture.Warnings ) messages.Add( $"{m} ({binding.Uniform}): {w}" );
				Interlocked.Increment( ref textures );
			}
			return data;
		} ) ) );

		// Texture files load by name too (Texture.Load), with the default settings
		Pump( Task.WhenAll( files.Where( f => AssetPath.Extension( f ) == "vtex" ).Select( async t =>
		{
			var texture = await importer.TextureAsync( t, new TextureImportSettings() ).ConfigureAwait( false );
			foreach ( var w in texture.Warnings ) messages.Add( $"{t}: {w}" );
			Interlocked.Increment( ref textures );
			return texture;
		} ) ) );

		var composed = compose ? Frtbox.Backend.Resources.Content.MaterialTextureBake.Run( importer, materials, messages.Add ).Textures : 0;
		return new Pass( importer.Stats, models.Count, materials.Count, textures, composed, [.. messages] );
	}

	static T Pump<T>( Task<T> task )
	{
		if ( !task.Wait( Timeout ) ) throw new TimeoutException( $"importing took longer than {Timeout.TotalMinutes} minutes" );
		return task.GetAwaiter().GetResult();
	}

	static JsonObject ReplaceSources( string folder, string assets, AssetRoots roots, AssetRedirectTable redirects, ImportCache cache )
	{
		var replace = Directory.EnumerateFiles( assets, "*", SearchOption.AllDirectories )
			.Where( f => Path.GetExtension( f ).ToLowerInvariant() is ".fbx" or ".obj" ).ToList();

		var backup = Path.Combine( Path.GetTempPath(), $"frtbox-export-sources-{Environment.ProcessId}-{Guid.NewGuid():N}" );
		long replacedBytes = 0;
		var originals = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		try
		{
			foreach ( var file in replace )
			{
				var bytes = File.ReadAllBytes( file );
				if ( ImportedSource.TryRead( bytes, out _ ) ) continue;
				var saved = Path.Combine( backup, Path.GetRelativePath( assets, file ) );
				Directory.CreateDirectory( Path.GetDirectoryName( saved )! );
				File.Move( file, saved );
				originals[file] = saved;
				File.WriteAllBytes( file, ImportedSource.Create( ImportCache.HashContent( bytes ) ) );
				replacedBytes += bytes.Length;
			}

			// Every stand-in must be served from the cache: what isn't gets its source back
			var check = Import( roots, redirects, cache, compose: false );
			var restored = originals.Keys.Where( f => check.Messages.Any( m => m.Contains( f, StringComparison.OrdinalIgnoreCase ) ) ).ToList();
			foreach ( var file in restored )
			{
				File.Move( originals[file], file, true );
				replacedBytes -= new FileInfo( file ).Length;
				Console.WriteLine( $"sources: {Path.GetRelativePath( assets, file )} ships as source, its import isn't all in the cache" );
			}

			Console.WriteLine( $"sources: {originals.Count - restored.Count} mesh files shipped as imported data ({replacedBytes / 1048576.0:0.0} MiB of source left out); check import parsed {check.Stats.MeshFilesParsed} mesh files and compressed {check.Stats.TexturesProcessed} textures" );
			return new JsonObject
			{
				["replaced"] = originals.Count - restored.Count,
				["replacedBytes"] = replacedBytes,
				["restored"] = restored.Count,
				["checkMeshFilesParsed"] = check.Stats.MeshFilesParsed,
				["checkTexturesCompressed"] = check.Stats.TexturesProcessed,
			};
		}
		finally
		{
			try { if ( Directory.Exists( backup ) ) Directory.Delete( backup, true ); }
			catch ( IOException ) { }
		}
	}
}

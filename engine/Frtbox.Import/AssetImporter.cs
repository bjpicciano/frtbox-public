using System.Collections.Concurrent;
using System.Diagnostics;
using Frtbox.Assets.Materials;
using Frtbox.Assets.Models;
using Frtbox.Assets.Paths;
using Frtbox.Assets.Redirects;
using Frtbox.Assets.Textures;
using Frtbox.Import.Cache;
using Frtbox.Import.Materials;
using Frtbox.Import.Meshes;
using Frtbox.Import.Models;
using Frtbox.Import.Textures;

namespace Frtbox.Import;

public sealed class AssetImporterOptions
{
	public ImportCache? Cache { get; init; }
	public AssetRedirectTable Redirects { get; init; } = AssetRedirectTable.Empty;
	public string ErrorModel { get; init; } = "models/dev/error.vmdl";
	// A native call already running (one FBX parse, one texture decode) finishes first.
	public TimeSpan DisposeTimeout { get; init; } = TimeSpan.FromSeconds( 10 );
}

public sealed class ImportStats
{
	public int MeshFilesParsed, MeshFilesFromCache, TexturesProcessed, TexturesFromCache, Models, Materials, Failures;
	public int MeshImports;
	public long MeshImportVertices;
	public long ParseTicks, TextureTicks, CacheReadTicks, HashTicks, MeshImportTicks;
	public TimeSpan ParseTime => Stopwatch.GetElapsedTime( 0, ParseTicks );
	public TimeSpan TextureTime => Stopwatch.GetElapsedTime( 0, TextureTicks );
	public TimeSpan CacheReadTime => Stopwatch.GetElapsedTime( 0, CacheReadTicks );
	public TimeSpan HashTime => Stopwatch.GetElapsedTime( 0, HashTicks );
	public TimeSpan MeshImportTime => Stopwatch.GetElapsedTime( 0, MeshImportTicks );
}

// Content never makes it throw: what can't be loaded comes back as the error model, material or texture with a diagnostic saying why.
public sealed class AssetImporter : IDisposable
{
	readonly AssetImporterOptions options;
	readonly ModelDocReader modelReader;
	readonly LoadTable<string, MeshScene> scenes = new( StringComparer.OrdinalIgnoreCase );
	readonly LoadTable<MeshImportRequest, MeshScene> imports = new( MeshImportRequest.LoadComparer );
	readonly LoadTable<string, TextureData> textures = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, Lazy<Task<MaterialData>>> materials = new( StringComparer.OrdinalIgnoreCase );
	readonly LoadTable<string, ModelData> models = new( StringComparer.OrdinalIgnoreCase );
	readonly CancellationTokenSource stop = new();
	int active;
	int disposed;

	public AssetRoots Roots { get; }
	public ImportCache? Cache => options.Cache;
	public ImportStats Stats { get; } = new();

	public AssetImporter( AssetRoots roots, AssetImporterOptions? options = null )
	{
		Roots = roots;
		this.options = options ?? new AssetImporterOptions();
		modelReader = new ModelDocReader( roots );
	}

	CancellationToken Stopping => stop.Token;

	static readonly AsyncLocal<bool> insideLoad = new();

	async Task<T> Run<T>( Func<Task<T>> load )
	{
		// Count first, then check: Dispose sets the flag first, then reads the count, so one of the two sees the other.
		Interlocked.Increment( ref active );
		try
		{
			if ( !insideLoad.Value && Volatile.Read( ref disposed ) != 0 ) throw new ObjectDisposedException( nameof( AssetImporter ) );
			insideLoad.Value = true;
			return await load().ConfigureAwait( false );
		}
		finally { Interlocked.Decrement( ref active ); }
	}

	static Task<T> Shared<TKey, T>( ConcurrentDictionary<TKey, Lazy<Task<T>>> map, TKey key, Func<Task<T>> start ) where TKey : notnull =>
		map.GetOrAdd( key, _ => new Lazy<Task<T>>( () => Task.Run( start ) ) ).Value;

	public void Invalidate()
	{
		scenes.Clear();
		imports.Clear();
		textures.Clear();
		materials.Clear();
		models.Clear();
		modelReader.Invalidate();
		Roots.Invalidate();
	}

	Task<T> Heavy<T>( Func<T> step ) => ImportThreads.RunAsync( step, Stopping );

	public string? Resolve( string resourcePath, string? relativeTo = null ) => ResolveWithReason( resourcePath, relativeTo ).FullPath;

	public (string? FullPath, string Reason) ResolveWithReason( string resourcePath, string? relativeTo = null )
	{
		AssetResolution r;
		try
		{
			r = Roots.Resolve( resourcePath, relativeTo );
			if ( !r.Found && options.Redirects.Resolve( resourcePath, Roots ) is { } redirect ) r = Roots.Resolve( redirect.SourcePath );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException )
		{
			return (null, $"{resourcePath} could not be looked up ({e.Message})");
		}
		if ( !r.Found || r.FullPath is null || r.Root is null ) return (null, $"{resourcePath} was not found");
		if ( PathGuard.Refusal( r.Root.FullPath, r.FullPath ) is { } refusal ) return (null, $"{resourcePath}: {refusal}");
		return (r.FullPath, "");
	}

	internal async Task<MeshScene> SceneAsync( string fullPath ) => ( await scenes.Get( Path.GetFullPath( fullPath ), async () => await LoadScene( fullPath ).ConfigureAwait( false ) ).ConfigureAwait( false ) )!;

	async Task<MeshScene> LoadScene( string fullPath )
	{
		var extension = Path.GetExtension( fullPath ).TrimStart( '.' ).ToLowerInvariant();
		if ( extension is not ("fbx" or "obj") ) throw new NotSupportedException( $".{extension} mesh files are not supported" );
		byte[]? bytes = null;
		long t0 = Stopwatch.GetTimestamp();
		if ( Cache is not { } baked || !baked.TryBakedHash( fullPath, out var hash ) )
		{
			bytes = await File.ReadAllBytesAsync( fullPath ).ConfigureAwait( false );
			Frtbox.Assets.Paths.GitLfsPointerException.ThrowIfPointer( bytes, fullPath );
			t0 = Stopwatch.GetTimestamp();
			hash = ImportedSource.HashOf( bytes );
			Cache?.Hashed( fullPath, bytes.Length, hash );
		}
		var key = ImportCache.Key( "mesh", extension, hash, $"limits={MeshLimits.MaxVerticesPerSurface},{MeshLimits.MaxIndicesPerSurface}" );
		Interlocked.Add( ref Stats.HashTicks, Stopwatch.GetTimestamp() - t0 );
		if ( Cache is { } cache )
		{
			long c0 = Stopwatch.GetTimestamp();
			bool hit = cache.TryRead( key, CacheFormats.ReadScene, out var cached );
			Interlocked.Add( ref Stats.CacheReadTicks, Stopwatch.GetTimestamp() - c0 );
			if ( hit )
			{
				Interlocked.Increment( ref Stats.MeshFilesFromCache );
				return cached;
			}
		}
		if ( bytes is null )
		{
			bytes = await File.ReadAllBytesAsync( fullPath ).ConfigureAwait( false );
			Frtbox.Assets.Paths.GitLfsPointerException.ThrowIfPointer( bytes, fullPath );
		}
		if ( ImportedSource.TryRead( bytes, out _ ) ) throw new InvalidDataException( $"{fullPath} was exported without its source, and its imported data is not in the import cache" );
		byte[] file = bytes;
		var scene = await Heavy( () =>
		{
			long p0 = Stopwatch.GetTimestamp();
			var s = extension == "fbx" ? FbxMeshLoader.Read( fullPath, file ) : ObjMeshLoader.Read( System.Text.Encoding.UTF8.GetString( file ) );
			MeshLimits.Sanitize( s );
			foreach ( var surface in s.Surfaces ) TangentGenerator.Generate( surface );
			Interlocked.Add( ref Stats.ParseTicks, Stopwatch.GetTimestamp() - p0 );
			return s;
		} ).ConfigureAwait( false );
		Interlocked.Increment( ref Stats.MeshFilesParsed );
		Cache?.Write( key, w => CacheFormats.Write( w, scene ), compress: true );
		return scene;
	}

	public Task<MeshScene?> MeshAsync( MeshImportRequest request ) => Run( () => imports.Get( request, async () =>
	{
		if ( request.FullPath is null ) return null;
		try
		{
			var scene = await SceneAsync( request.FullPath ).ConfigureAwait( false );
			var warnings = new List<string>();
			long a0 = Stopwatch.GetTimestamp();
			var result = MeshAssembler.Apply( scene, MeshAssembler.Sanitize( request.Options, warnings ) );
			Interlocked.Add( ref Stats.MeshImportTicks, Stopwatch.GetTimestamp() - a0 );
			Interlocked.Increment( ref Stats.MeshImports );
			Interlocked.Add( ref Stats.MeshImportVertices, result.Surfaces.Sum( x => (long)x.Positions.Length ) );
			result.Warnings.AddRange( warnings );
			// Huge (finite) options can still overflow vertices to infinity.
			MeshLimits.Sanitize( result );
			return result;
		}
		catch ( Exception e ) when ( e is not OperationCanceledException )
		{
			Interlocked.Increment( ref Stats.Failures );
			return new MeshScene { Warnings = [$"could not be read: {Describe( e )}"], Unreadable = true };
		}
	} ) );

	static string Describe( Exception e ) => e is AggregateException { InnerException: { } inner } ? Describe( inner ) : $"{e.GetType().Name}: {e.Message}";

	public Task<ModelData> ModelAsync( string resourcePath, ModelParts parts = ModelParts.All ) => Run( async () =>
		( await models.Get( $"{AssetPath.Key( resourcePath )}|{parts}", async () =>
		{
			try { return await LoadModel( resourcePath, parts, resourcePath ).ConfigureAwait( false ); }
			catch ( Exception e ) when ( e is not OperationCanceledException )
			{
				Interlocked.Increment( ref Stats.Failures );
				return await ErrorModel( resourcePath, parts, $"{resourcePath} could not be loaded ({Describe( e )}); showing the error model" ).ConfigureAwait( false );
			}
		} ).ConfigureAwait( false ) )! );

	async Task<ModelData> ErrorModel( string requested, ModelParts parts, string reason, string? failed = null )
	{
		ModelData data;
		try
		{
			// The error model failing to load is not answered with itself
			data = options.ErrorModel.Equals( requested, StringComparison.OrdinalIgnoreCase ) || options.ErrorModel.Equals( failed, StringComparison.OrdinalIgnoreCase ) || Resolve( options.ErrorModel ) is null
				? new ModelData { Path = AssetPath.Normalize( requested ) }
				: await LoadModel( options.ErrorModel, parts, requested ).ConfigureAwait( false );
		}
		catch ( Exception e ) when ( e is not OperationCanceledException )
		{
			data = new ModelData { Path = AssetPath.Normalize( requested ) };
			data.Warnings.Add( $"the error model could not be loaded either ({Describe( e )})" );
		}
		data.Warnings.Insert( 0, reason );
		data.IsError = true;
		return data;
	}

	async Task<ModelData> LoadModel( string resourcePath, ModelParts parts, string identity )
	{
		var made = Roots.Resolve( resourcePath ).Found ? resourcePath : options.Redirects.Resolve( resourcePath, Roots )?.SourcePath;
		if ( ProceduralModels.TryGet( made, out var make ) ) return await make( AssetPath.Normalize( identity ), this ).ConfigureAwait( false );

		var (full, why) = ResolveWithReason( resourcePath );
		if ( full is null ) return await ErrorModel( identity, parts, $"{why}; showing the error model", resourcePath ).ConfigureAwait( false );
		var source = modelReader.ReadFile( full, AssetPath.Normalize( identity ) );
		if ( source.Document is null || source.Root is null )
			return await ErrorModel( identity, parts, $"{resourcePath} could not be read ({source.Diagnostics.FirstOrDefault()?.ToString() ?? "no document"}); showing the error model", resourcePath ).ConfigureAwait( false );
		var requests = source.MeshImports( Roots );
		var loaded = new Dictionary<MeshImportRequest, MeshScene?>( MeshImportRequest.LoadComparer );
		bool render = parts.HasFlag( ModelParts.Render ) || source.PhysicsShapes.Any( s => s.Kind is PhysicsShapeKind.HullFromRender or PhysicsShapeKind.MeshFromRender );
		bool Wanted( MeshImportRequest r ) => r.Purpose switch
		{
			MeshImportPurpose.Physics => parts.HasFlag( ModelParts.Collision ),
			MeshImportPurpose.Render => render,
			MeshImportPurpose.Animation => parts.HasFlag( ModelParts.Render ),
			_ => false,
		};
		var warnings = new List<string>();
		var wanted = requests.Where( Wanted ).Distinct( MeshImportRequest.LoadComparer ).ToList();
		foreach ( var r in wanted.Where( r => r.FullPath is not null ).ToList() )
		{
			// Mesh files come from inside the asset roots only.
			if ( Roots.Locate( r.FullPath! ) is not { } located || PathGuard.Refusal( located.Root.FullPath, r.FullPath! ) is { } refusal )
			{
				warnings.Add( $"{r.ResourcePath}: refused, it is outside the asset roots or reached through a link" );
				wanted.Remove( r );
				loaded[r] = null;
			}
		}
		var results = await Task.WhenAll( wanted.Select( async r => (r, await MeshAsync( r ).ConfigureAwait( false )) ) ).ConfigureAwait( false );
		foreach ( var (r, s) in results ) loaded[r] = s;

		var primitives = render && source.RenderPrimitives.Count > 0 ? await Primitives( full, source ).ConfigureAwait( false ) : null;
		var data = ModelBuilder.Build( source, requests, r => loaded.GetValueOrDefault( r ), ResolveMaterial, parts, primitives is null ? null : i => primitives[i] );
		data.Warnings.InsertRange( 0, warnings );
		data.InputFiles.AddRange( requests.Select( r => r.FullPath ).OfType<string>().Concat( source.PrefabDocuments.Values.Select( p => p.FullPath ) ).Distinct( StringComparer.OrdinalIgnoreCase ) );
		data.MissingFiles.AddRange( requests.Where( r => r.FullPath is null && r.ResourcePath.Length > 0 ).Select( r => AssetPath.Normalize( r.ResourcePath ) ).Distinct( StringComparer.OrdinalIgnoreCase ) );
		Interlocked.Increment( ref Stats.Models );

		// A model its unloaded render meshes leave nothing to draw is the error model, not an invisible one.
		var unloaded = parts.HasFlag( ModelParts.Render )
			? requests.Where( r => r.Purpose == MeshImportPurpose.Render && loaded.GetValueOrDefault( r ) is null or { Unreadable: true } ).Distinct( MeshImportRequest.LoadComparer ).ToList()
			: [];
		if ( unloaded.Count == 0 ) return data;
		var failed = $"{AssetPath.Normalize( identity )}: {Unloaded( unloaded[0], loaded.GetValueOrDefault( unloaded[0] ) )}{(unloaded.Count > 1 ? $" (and {unloaded.Count - 1} more of its mesh files)" : "")}";
		if ( data.HasRenderGeometry )
		{
			data.Warnings.Insert( 0, $"{failed}; the rest of the model is drawn" );
			data.Incomplete = true;
			return data;
		}
		var error = await ErrorModel( identity, parts, $"{failed}; showing the error model", resourcePath ).ConfigureAwait( false );
		error.Warnings.AddRange( data.Warnings );
		// It loads again when a file it named appears or one it read changes
		error.InputFiles.AddRange( data.InputFiles.Except( error.InputFiles, StringComparer.OrdinalIgnoreCase ) );
		error.MissingFiles.AddRange( data.MissingFiles.Except( error.MissingFiles, StringComparer.OrdinalIgnoreCase ) );
		return error;
	}

	static string Unloaded( MeshImportRequest request, MeshScene? scene )
	{
		if ( request.ResourcePath.Length == 0 ) return "a render mesh names no file";
		if ( scene is { Warnings: [var reason, ..] } ) return $"{request.ResourcePath} {reason}";
		return request.FullPath is null ? $"{request.ResourcePath} was not found" : $"{request.ResourcePath} was refused: it is outside the asset roots or reached through a link";
	}

	// Cached: a game's generated models can be thousands of polygons written into the .vmdl itself.
	async Task<List<(MeshSurface Surface, string Material)>[]> Primitives( string fullPath, ModelSource source )
	{
		var parts = new List<string> { ImportCache.HashFile( Cache, fullPath ) };
		foreach ( var prefab in source.PrefabDocuments.Values.OrderBy( p => p.FullPath, StringComparer.Ordinal ) )
			parts.Add( ImportCache.HashFile( Cache, prefab.FullPath ) );
		var key = ImportCache.Key( "primitives", [.. parts] );
		if ( Cache is { } cache && cache.TryRead( key, CacheFormats.ReadPrimitives, out var cached ) && cached.Length == source.RenderPrimitives.Count ) return cached;
		var built = await Heavy( () => source.RenderPrimitives.Select( p => ModelBuilder.BuildPrimitive( p, source.Transform ) ).ToArray() ).ConfigureAwait( false );
		Cache?.Write( key, w => CacheFormats.Write( w, built ), compress: true );
		return built;
	}

	public string? ResolveMaterial( IReadOnlyList<string> candidates )
	{
		foreach ( var c in candidates )
			if ( Resolve( c ) is not null ) return AssetPath.Normalize( c );
		return null;
	}

	public Task<MaterialData> MaterialAsync( string resourcePath ) => Run( () => Shared( materials, AssetPath.Key( resourcePath ), () =>
	{
		try
		{
			var (full, why) = ResolveWithReason( resourcePath );
			if ( full is null ) return Task.FromResult( ErrorMaterial( resourcePath, $"{why}; using the error material" ) );
			var source = MaterialReader.ReadFile( full, AssetPath.Normalize( resourcePath ) );
			var data = MaterialTranslator.Translate( source );
			foreach ( var d in source.Diagnostics.Where( d => d.Severity == Frtbox.Assets.AssetDiagnosticSeverity.Error ) ) data.Warnings.Add( d.ToString() );
			Interlocked.Increment( ref Stats.Materials );
			return Task.FromResult( data );
		}
		catch ( Exception e ) when ( e is not OperationCanceledException )
		{
			Interlocked.Increment( ref Stats.Failures );
			return Task.FromResult( ErrorMaterial( resourcePath, $"{resourcePath} could not be read ({Describe( e )}); using the error material" ) );
		}
	} ) );

	static MaterialData ErrorMaterial( string path, string reason )
	{
		var m = new MaterialData { Path = path, Kind = MaterialShaderKind.Error };
		m.Warnings.Add( reason );
		return m;
	}

	public Task<TextureData> TextureAsync( MaterialTextureBinding binding )
	{
		if ( binding.Path is null ) return Task.FromResult( TextureImporter.Constant( binding.Constant ?? [1, 1, 1, 1], binding.Settings.Kind ) );
		return TextureAsync( binding.Path, binding.Settings );
	}

	public Task<TextureData> TextureAsync( string resourcePath, TextureImportSettings settings ) => Run( async () =>
		( await textures.Get( $"{AssetPath.Key( resourcePath )}|{settings.Key}", async () =>
		{
			try { return await LoadTexture( resourcePath, settings ).ConfigureAwait( false ); }
			catch ( Exception e ) when ( e is not OperationCanceledException )
			{
				Interlocked.Increment( ref Stats.Failures );
				return TextureImporter.ErrorTexture( settings, $"{resourcePath}: {Describe( e )}" );
			}
		} ).ConfigureAwait( false ) )! );

	async Task<TextureData> LoadTexture( string resourcePath, TextureImportSettings settings )
	{
		var (full, why) = ResolveWithReason( resourcePath );
		if ( full is null ) throw new FileNotFoundException( why, resourcePath );
		var extension = Path.GetExtension( full ).TrimStart( '.' ).ToLowerInvariant();
		var keyParts = new List<string>();
		IReadOnlyList<TextureSequenceFrames> sheet = [];
		List<string>? sheetImages = null;
		if ( extension == "vtex" )
		{
			var vtex = TextureReader.ReadFile( full, AssetPath.Normalize( resourcePath ) );
			keyParts.Add( ImportCache.HashFile( Cache, full ) );
			sheet = TextureSheetLayout.Frames( vtex.Sequences );
			if ( TextureSheetLayout.Images( vtex.Sequences ) is { Count: > 1 } images )
			{
				sheetImages = [];
				foreach ( var image in images )
				{
					var (imageFull, imageWhy) = ResolveWithReason( image, AssetPath.Directory( AssetPath.Normalize( resourcePath ) ) );
					sheetImages.Add( imageFull ?? throw new FileNotFoundException( $"{resourcePath}: its image: {imageWhy}", image ) );
				}
			}
			var input = vtex.Inputs.FirstOrDefault() ?? throw new InvalidDataException( $"{resourcePath} names no image" );
			var (inputFull, inputWhy) = ResolveWithReason( input.Path, AssetPath.Directory( AssetPath.Normalize( resourcePath ) ) );
			if ( inputFull is null )
			{
				// The view's lookup tables have no image in the repo: they are made from what they are, once, and kept in the cache
				if ( Textures.LookupTextures.Makes( resourcePath ) )
				{
					var lookupKey = ImportCache.Key( "lookup-texture", [AssetPath.Normalize( resourcePath ), Textures.LookupTextures.Version] );
					if ( Cache is { } lookupCache && lookupCache.TryRead( lookupKey, CacheFormats.ReadTexture, out var kept ) ) return kept;
					var made = await Heavy( () => Textures.LookupTextures.Generate( resourcePath )! ).ConfigureAwait( false );
					Cache?.Write( lookupKey, w => CacheFormats.Write( w, made ) );
					return made;
				}

				throw new FileNotFoundException( $"{resourcePath}: its image: {inputWhy}", input.Path );
			}
			var space = vtex.InputColorSpace.Length > 0 ? vtex.InputColorSpace : input.ColorSpace;
			settings = settings with { Cube = settings.Cube || vtex.IsCubemap, Kind = space.Equals( "linear", StringComparison.OrdinalIgnoreCase ) && settings.Kind == TextureKind.Color ? TextureKind.Linear : settings.Kind };
			full = inputFull;
			extension = Path.GetExtension( full ).TrimStart( '.' ).ToLowerInvariant();
		}
		if ( extension is "exr" or "hdr" && settings.Kind is TextureKind.Color or TextureKind.Linear ) settings = settings with { Kind = TextureKind.Hdr };

		// Already what the GPU takes, so neither processed nor cached
		if ( extension == "dds" ) return Textures.Dds.Read( await File.ReadAllBytesAsync( full ).ConfigureAwait( false ) );

		if ( sheetImages is not null )
		{
			var files = new List<(byte[] File, string Extension)>();
			var exported = false;
			foreach ( var image in sheetImages )
			{
				var file = await File.ReadAllBytesAsync( image ).ConfigureAwait( false );
				Frtbox.Assets.Paths.GitLfsPointerException.ThrowIfPointer( file, image );
				exported |= ImportedSource.TryRead( file, out _ );
				files.Add( (file, Path.GetExtension( image ).TrimStart( '.' ).ToLowerInvariant()) );
				keyParts.Add( ImportedSource.HashOf( file ) );
			}

			var sheetKey = ImportCache.Key( "texture-sheet", [settings.Key, .. keyParts] );
			if ( Cache is not { } sheetCache || !sheetCache.TryRead( sheetKey, CacheFormats.ReadTexture, out var packed ) )
			{
				if ( exported ) throw new InvalidDataException( $"{full} was exported without its images, and its imported data for these settings ({settings.Key}) is not in the import cache" );
				packed = await Heavy( () => TextureImporter.ImportSheet( files, settings ) ).ConfigureAwait( false );
				Interlocked.Increment( ref Stats.TexturesProcessed );
				Cache?.Write( sheetKey, w => CacheFormats.Write( w, packed ) );
			}

			packed.Sequences = sheet;
			return packed;
		}

		byte[]? read = null;
		if ( Cache is not { } baked || !baked.TryBakedHash( full, out var imageHash ) )
		{
			read = await File.ReadAllBytesAsync( full ).ConfigureAwait( false );
			Frtbox.Assets.Paths.GitLfsPointerException.ThrowIfPointer( read, full );
			imageHash = ImportedSource.HashOf( read );
			Cache?.Hashed( full, read.Length, imageHash );
		}
		keyParts.Add( imageHash );
		var key = ImportCache.Key( "texture", [extension, settings.Key, .. keyParts] );
		if ( Cache is { } cache )
		{
			long c0 = Stopwatch.GetTimestamp();
			bool hit = cache.TryRead( key, CacheFormats.ReadTexture, out var cached );
			Interlocked.Add( ref Stats.CacheReadTicks, Stopwatch.GetTimestamp() - c0 );
			if ( hit )
			{
				Interlocked.Increment( ref Stats.TexturesFromCache );
				cached.Sequences = sheet;
				return cached;
			}
		}
		if ( read is null )
		{
			read = await File.ReadAllBytesAsync( full ).ConfigureAwait( false );
			Frtbox.Assets.Paths.GitLfsPointerException.ThrowIfPointer( read, full );
		}
		byte[] bytes = read;
		if ( ImportedSource.TryRead( bytes, out _ ) ) throw new InvalidDataException( $"{full} was exported without its source, and its imported data for these settings ({settings.Key}) is not in the import cache" );
		var data = await Heavy( () =>
		{
			long t0 = Stopwatch.GetTimestamp();
			var d = TextureImporter.Import( bytes, extension, settings, full );
			Interlocked.Add( ref Stats.TextureTicks, Stopwatch.GetTimestamp() - t0 );
			return d;
		} ).ConfigureAwait( false );
		Interlocked.Increment( ref Stats.TexturesProcessed );
		Cache?.Write( key, w => CacheFormats.Write( w, data ) );
		data.Sequences = sheet;
		return data;
	}

	public ModelData Model( string resourcePath, ModelParts parts = ModelParts.All ) => ModelAsync( resourcePath, parts ).GetAwaiter().GetResult();

	public MaterialData Material( string resourcePath ) => MaterialAsync( resourcePath ).GetAwaiter().GetResult();

	public TextureData Texture( string resourcePath, TextureImportSettings settings ) => TextureAsync( resourcePath, settings ).GetAwaiter().GetResult();

	public void Dispose()
	{
		if ( Interlocked.Exchange( ref disposed, 1 ) != 0 ) return;
		stop.Cancel();
		var deadline = Stopwatch.StartNew();
		while ( Volatile.Read( ref active ) > 0 && deadline.Elapsed < options.DisposeTimeout ) Thread.Sleep( 1 );
		if ( Volatile.Read( ref active ) == 0 )
		{
			stop.Dispose();
		}
	}
}

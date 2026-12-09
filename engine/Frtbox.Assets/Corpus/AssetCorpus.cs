using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Frtbox.Assets.KeyValues;
using Frtbox.Assets.Materials;
using Frtbox.Assets.Models;
using Frtbox.Assets.Paths;
using Frtbox.Assets.Resources;
using Frtbox.Assets.Textures;

namespace Frtbox.Assets.Corpus;

public sealed record CorpusFile( string FullPath, AssetRoot Root, string ResourcePath )
{
	public string Extension => AssetPath.Extension( ResourcePath );
}

public sealed class ReferenceProblem( string path, AssetResolutionStatus status, AssetReferenceKind kind )
{
	public string Path { get; } = path;
	public AssetResolutionStatus Status { get; } = status;
	public AssetReferenceKind Kind { get; } = kind;
	public string? Root { get; set; }
	public ConcurrentBag<string> ReferencedBy { get; } = [];
}

public sealed class CorpusReport
{
	public string Name { get; init; } = "";

	public ConcurrentDictionary<string, int> Files { get; } = new();
	public ConcurrentBag<(string Path, string Message)> Failures { get; } = [];
	public ConcurrentDictionary<string, int> DiagnosticCodes { get; } = new();
	public ConcurrentBag<AssetDiagnostic> Warnings { get; } = [];

	public ConcurrentDictionary<string, int> NodeClasses { get; } = new();
	public ConcurrentDictionary<string, int> MaterialParameters { get; } = new( StringComparer.OrdinalIgnoreCase );
	public ConcurrentDictionary<string, MaterialParameterCategory> MaterialParameterCategories { get; } = new( StringComparer.OrdinalIgnoreCase );
	public ConcurrentDictionary<MaterialTextureRole, int> TextureRoles { get; } = new();
	public ConcurrentDictionary<string, int> UnknownTextureParameters { get; } = new( StringComparer.OrdinalIgnoreCase );
	public ConcurrentDictionary<string, long> ParseTicksByExtension { get; } = new();
	public ConcurrentDictionary<string, int> Shaders { get; } = new( StringComparer.OrdinalIgnoreCase );
	public ConcurrentDictionary<string, int> TextureFormats { get; } = new();

	public int ReferenceCount;
	public int ResolvedCount;
	public ConcurrentDictionary<string, int> ResolvedByRoot { get; } = new();
	public ConcurrentDictionary<string, ReferenceProblem> Unresolved { get; } = new( StringComparer.OrdinalIgnoreCase );

	public int SaveChecked;
	public int SaveIdentical;
	public ConcurrentBag<string> SaveChanged { get; } = [];

	public int LayoutChecked;
	public int LayoutEqual;
	public ConcurrentBag<string> LayoutChanged { get; } = [];

	public int SkinRemaps;
	public int SkinRemapsFromDefault;
	public int SkinRemapsResolved;
	public int SkinRemapsShadowed;
	public ConcurrentBag<string> SkinRemapsUnresolved { get; } = [];

	public TimeSpan ReadTime { get; set; }
	public TimeSpan ParseTime { get; set; }
	public TimeSpan ResolveTime { get; set; }
	public TimeSpan WallTime { get; set; }

	public IEnumerable<ReferenceProblem> Missing => Unresolved.Values.Where( x => x.Status == AssetResolutionStatus.Missing );
	public IEnumerable<ReferenceProblem> Untracked => Unresolved.Values.Where( x => x.Status == AssetResolutionStatus.UntrackedSource );

	public int FileCount => Files.Values.Sum();

	internal static void Count<TKey>( ConcurrentDictionary<TKey, int> counts, TKey key, int amount = 1 ) where TKey : notnull
		=> counts.AddOrUpdate( key, amount, ( _, v ) => v + amount );

	public string ToText( int top = 50 )
	{
		var sb = new StringBuilder();
		sb.AppendLine( $"== {Name} ==" );
		sb.AppendLine( $"Files: {FileCount} ({string.Join( ", ", Files.OrderByDescending( x => x.Value ).Select( x => $"{x.Value} .{x.Key}" ) )})" );
		sb.AppendLine( $"Parse failures: {Failures.Count}" );
		foreach ( var (path, message) in Failures.OrderBy( x => x.Path ).Take( top ) ) sb.AppendLine( $"  {path}: {message}" );
		sb.AppendLine( $"Time: read {ReadTime.TotalMilliseconds:0} ms, parse {ParseTime.TotalMilliseconds:0} ms, resolve {ResolveTime.TotalMilliseconds:0} ms (thread time summed); wall {WallTime.TotalMilliseconds:0} ms" );
		sb.AppendLine( $"  parse by type: {string.Join( ", ", ParseTicksByExtension.OrderByDescending( x => x.Value ).Select( x => $".{x.Key} {Stopwatch.GetElapsedTime( 0, x.Value ).TotalMilliseconds:0} ms ({Stopwatch.GetElapsedTime( 0, x.Value ).TotalMicroseconds / Math.Max( 1, Files.GetValueOrDefault( x.Key ) ):0} us each)" ) )}" );

		if ( SaveChecked > 0 ) sb.AppendLine( $"Untouched saves: {SaveIdentical} of {SaveChecked} byte-identical; forced re-layout: {LayoutEqual} of {LayoutChecked} read back equal" );
		foreach ( var path in SaveChanged.Order().Take( top ) ) sb.AppendLine( $"  save changed {path}" );
		foreach ( var path in LayoutChanged.Order().Take( top ) ) sb.AppendLine( $"  layout changed {path}" );
		if ( SkinRemaps > 0 ) sb.AppendLine( $"Skin remaps: {SkinRemaps}; from a default remap's result {SkinRemapsFromDefault}, of which resolve {SkinRemapsResolved}; {SkinRemapsShadowed} more repeat an earlier remap in their skin" );
		foreach ( var remap in SkinRemapsUnresolved.Order().Take( top ) ) sb.AppendLine( $"  unresolved skin remap {remap}" );
		sb.AppendLine( $"Diagnostics: {string.Join( ", ", DiagnosticCodes.OrderByDescending( x => x.Value ).Select( x => $"{x.Key} {x.Value}" ) )}" );

		var interpreted = NodeClasses.Where( x => ModelDocReader.Classify( x.Key ) == ModelNodeStatus.Interpreted ).ToList();
		var preserved = NodeClasses.Where( x => ModelDocReader.Classify( x.Key ) == ModelNodeStatus.Preserved ).ToList();
		var unknown = NodeClasses.Where( x => ModelDocReader.Classify( x.Key ) == ModelNodeStatus.Unknown ).ToList();
		sb.AppendLine( $"ModelDoc node classes: {NodeClasses.Count} classes, {NodeClasses.Values.Sum()} nodes; interpreted {interpreted.Count} classes / {interpreted.Sum( x => x.Value )} nodes, preserved {preserved.Count} / {preserved.Sum( x => x.Value )}, unknown {unknown.Count} / {unknown.Sum( x => x.Value )}" );
		foreach ( var (name, count) in NodeClasses.OrderByDescending( x => x.Value ).Take( top ) )
			sb.AppendLine( $"  {count,7} {name} [{ModelDocReader.Classify( name )}]" );
		if ( unknown.Count > 0 ) sb.AppendLine( $"  unknown: {string.Join( ", ", unknown.OrderByDescending( x => x.Value ).Select( x => $"{x.Key} {x.Value}" ) )}" );

		var byCategory = MaterialParameterCategories.GroupBy( x => x.Value ).ToDictionary( g => g.Key, g => (Names: g.Count(), Uses: g.Sum( x => MaterialParameters.GetValueOrDefault( x.Key ) )) );
		sb.AppendLine( $"Material parameters: {MaterialParameters.Count} names, {MaterialParameters.Values.Sum()} uses; by category {string.Join( ", ", byCategory.OrderByDescending( x => x.Value.Uses ).Select( x => $"{x.Key} {x.Value.Names}/{x.Value.Uses}" ) )}" );
		foreach ( var (name, count) in MaterialParameters.OrderByDescending( x => x.Value ).Take( top ) )
			sb.AppendLine( $"  {count,7} {name} [{MaterialParameterCategories.GetValueOrDefault( name )}]" );
		sb.AppendLine( $"Texture roles: {string.Join( ", ", TextureRoles.OrderByDescending( x => x.Value ).Select( x => $"{x.Key} {x.Value}" ) )}" );
		if ( !UnknownTextureParameters.IsEmpty ) sb.AppendLine( $"  unknown role: {string.Join( ", ", UnknownTextureParameters.OrderByDescending( x => x.Value ).Take( top ).Select( x => $"{x.Key} {x.Value}" ) )}" );
		sb.AppendLine( $"Shaders: {string.Join( ", ", Shaders.OrderByDescending( x => x.Value ).Take( top ).Select( x => $"{x.Key} {x.Value}" ) )}" );
		if ( !TextureFormats.IsEmpty ) sb.AppendLine( $"Texture sources: {string.Join( ", ", TextureFormats.Select( x => $"{x.Key} {x.Value}" ) )}" );

		var missing = Missing.ToList();
		var untracked = Untracked.ToList();
		sb.AppendLine( $"References: {ReferenceCount}, resolved {ResolvedCount} ({string.Join( ", ", ResolvedByRoot.OrderByDescending( x => x.Value ).Select( x => $"{x.Key} {x.Value}" ) )})" );
		sb.AppendLine( $"  untracked sources (only a .meta in the repo): {untracked.Count} paths, {untracked.Sum( x => x.ReferencedBy.Count )} references" );
		sb.AppendLine( $"  missing: {missing.Count} paths, {missing.Sum( x => x.ReferencedBy.Count )} references" );
		foreach ( var m in missing.OrderByDescending( x => x.ReferencedBy.Count ).ThenBy( x => x.Path ).Take( top ) )
			sb.AppendLine( $"    {m.Path} [{m.Kind}] from {m.ReferencedBy.Count}: {string.Join( ", ", m.ReferencedBy.Distinct().Order().Take( 3 ) )}" );

		return sb.ToString();
	}
}

public static class AssetCorpus
{
	public static IReadOnlySet<string> Extensions { get; } = new HashSet<string>( StringComparer.OrdinalIgnoreCase )
	{
		"vmdl", "vmdl_prefab", "vmat", "vtex", "sound", "surface", "decal", "sndscape", "vpcf", "vsndevts", "scene", "prefab",
	};

	static readonly HashSet<string> SkippedDirectories = new( StringComparer.OrdinalIgnoreCase ) { "bin", "obj", ".sbox", ".source2", ".git", ".vs" };

	public static IEnumerable<CorpusFile> Enumerate( AssetRoot root, IReadOnlySet<string>? extensions = null )
	{
		extensions ??= Extensions;
		var stack = new Stack<string>();
		stack.Push( root.FullPath );
		int prefix = Path.TrimEndingDirectorySeparator( root.FullPath ).Length + 1;
		while ( stack.Count > 0 )
		{
			var dir = stack.Pop();
			foreach ( var sub in Directory.EnumerateDirectories( dir ) )
				if ( !SkippedDirectories.Contains( Path.GetFileName( sub ) ) ) stack.Push( sub );

			foreach ( var file in Directory.EnumerateFiles( dir ) )
			{
				if ( !extensions.Contains( AssetPath.Extension( file ) ) ) continue;
				yield return new CorpusFile( file, root, file[prefix..].Replace( '\\', '/' ) );
			}
		}
	}

	public static CorpusReport Scan( string name, IReadOnlyList<CorpusFile> files, AssetRoots roots, bool parallel = true, bool checkSaves = false )
	{
		var report = new CorpusReport { Name = name };
		var readers = new ConcurrentDictionary<string, (AssetRoots Roots, ModelDocReader Reader)>( StringComparer.OrdinalIgnoreCase );
		long readTicks = 0, parseTicks = 0, resolveTicks = 0;
		var wall = Stopwatch.StartNew();

		void One( CorpusFile file )
		{
			var (fileRoots, modelReader) = readers.GetOrAdd( file.Root.FullPath, _ =>
			{
				var r = roots.WithFirst( file.Root );
				return (r, new ModelDocReader( r ));
			} );

			long t0 = Stopwatch.GetTimestamp();
			string text;
			byte[] bytes;
			try
			{
				bytes = File.ReadAllBytes( file.FullPath );
				text = SourceText.Decode( bytes );
			}
			catch ( IOException e )
			{
				report.Failures.Add( (file.ResourcePath, e.Message) );
				return;
			}

			long t1 = Stopwatch.GetTimestamp();
			SourceAsset? asset = null;
			try
			{
				asset = Parse( file, text, modelReader, report );
			}
			catch ( Exception e )
			{
				report.Failures.Add( (file.ResourcePath, $"reader threw {e.GetType().Name}: {e.Message}") );
			}

			long t2 = Stopwatch.GetTimestamp();
			CorpusReport.Count( report.Files, file.Extension );
			if ( checkSaves && asset is not null ) CheckSaves( file, bytes, asset, report );
			report.ParseTicksByExtension.AddOrUpdate( file.Extension, t2 - t1, ( _, v ) => v + (t2 - t1) );

			if ( asset is not null )
			{
				foreach ( var d in asset.Diagnostics )
				{
					CorpusReport.Count( report.DiagnosticCodes, d.Code );
					if ( d.Severity == AssetDiagnosticSeverity.Error ) report.Failures.Add( (file.ResourcePath, d.ToString()) );
					else if ( d.Severity == AssetDiagnosticSeverity.Warning ) report.Warnings.Add( d with { Location = $"{file.ResourcePath}: {d.Location}" } );
				}

				foreach ( var reference in asset.References )
				{
					Interlocked.Increment( ref report.ReferenceCount );
					var resolution = reference.Resolve( fileRoots );
					if ( resolution.Found )
					{
						Interlocked.Increment( ref report.ResolvedCount );
						CorpusReport.Count( report.ResolvedByRoot, resolution.Root!.Name );
						continue;
					}

					if ( resolution.Status == AssetResolutionStatus.Empty ) continue;
					var problem = report.Unresolved.GetOrAdd( resolution.Path.ToLowerInvariant(), _ => new ReferenceProblem( resolution.Path, resolution.Status, reference.Kind ) { Root = resolution.Root?.Name } );
					problem.ReferencedBy.Add( file.ResourcePath );
				}
			}

			long t3 = Stopwatch.GetTimestamp();
			Interlocked.Add( ref readTicks, t1 - t0 );
			Interlocked.Add( ref parseTicks, t2 - t1 );
			Interlocked.Add( ref resolveTicks, t3 - t2 );
		}

		if ( parallel ) Parallel.ForEach( files, new ParallelOptions { MaxDegreeOfParallelism = Math.Min( 8, Environment.ProcessorCount ) }, One );
		else foreach ( var file in files ) One( file );

		report.WallTime = wall.Elapsed;
		report.ReadTime = Stopwatch.GetElapsedTime( 0, readTicks );
		report.ParseTime = Stopwatch.GetElapsedTime( 0, parseTicks );
		report.ResolveTime = Stopwatch.GetElapsedTime( 0, resolveTicks );
		return report;
	}

	static void CheckSaves( CorpusFile file, byte[] bytes, SourceAsset asset, CorpusReport report )
	{
		ISourceDocument? document = asset switch
		{
			ModelSource m => m.Document,
			MaterialSource m => m.Document,
			ResourceSource r => r.Kv3,
			_ => null,
		};
		if ( document is null ) return;

		Interlocked.Increment( ref report.SaveChecked );
		if ( SourceText.Encode( document.Write() ).AsSpan().SequenceEqual( bytes ) ) Interlocked.Increment( ref report.SaveIdentical );
		else report.SaveChanged.Add( file.ResourcePath );

		Interlocked.Increment( ref report.LayoutChecked );
		bool equal;
		string written;
		if ( document is Kv3Document kv3 )
		{
			written = Kv3Writer.WriteLayout( kv3 );
			equal = Kv3Reader.TryParse( written, out var again, out _ ) && again!.Header == kv3.Header && again.Root.ContentEquals( kv3.Root );
		}
		else
		{
			var kv1 = (KeyValues1Document)document;
			written = kv1.Layout.Apply( KeyValues1Writer.Write( kv1.Root ) );
			equal = KeyValues1Reader.TryParse( written, out var again, out _ ) && again!.ContentEquals( kv1.Root );
		}

		equal &= TextLayout.Detect( written ) with { EndsWithNewLine = document.Layout.EndsWithNewLine } == document.Layout;
		if ( equal ) Interlocked.Increment( ref report.LayoutEqual );
		else report.LayoutChanged.Add( file.ResourcePath );
	}

	static void CountSkinRemaps( CorpusFile file, ModelSource model, CorpusReport report )
	{
		var defaults = model.DefaultMaterialGroup?.Remaps ?? [];
		foreach ( var skin in model.MaterialGroups.Where( x => !x.IsDefault ) )
		{
			foreach ( var remap in skin.Remaps )
			{
				Interlocked.Increment( ref report.SkinRemaps );
				var source = defaults.FirstOrDefault( x => string.Equals( AssetPath.Normalize( x.To ), AssetPath.Normalize( remap.From ), StringComparison.OrdinalIgnoreCase ) );
				if ( source is null ) continue;

				// A second skin remap of the same material can't win; ModelDoc applies the first.
				if ( skin.Remaps.First( x => string.Equals( AssetPath.Normalize( x.From ), AssetPath.Normalize( remap.From ), StringComparison.OrdinalIgnoreCase ) ) != remap )
				{
					Interlocked.Increment( ref report.SkinRemapsShadowed );
					continue;
				}

				Interlocked.Increment( ref report.SkinRemapsFromDefault );
				var got = model.MaterialCandidates( source.From, null, skin.Name );
				if ( got.Count == 1 && string.Equals( got[0], AssetPath.Normalize( remap.To ), StringComparison.OrdinalIgnoreCase ) ) Interlocked.Increment( ref report.SkinRemapsResolved );
				else report.SkinRemapsUnresolved.Add( $"{file.ResourcePath} skin {skin.Name}: {source.From} gave {string.Join( ", ", got )}, not {remap.To}" );
			}
		}
	}

	static SourceAsset? Parse( CorpusFile file, string text, ModelDocReader modelReader, CorpusReport report )
	{
		switch ( file.Extension )
		{
			case "vmdl":
				{
					var model = modelReader.Parse( text, file.ResourcePath );
					foreach ( var node in model.AllNodes ) CorpusReport.Count( report.NodeClasses, node.Class );
					CountSkinRemaps( file, model, report );
					return model;
				}

			case "vmdl_prefab":
				{
					// Prefabs are counted where models expand them; here they only need to parse.
					Kv3Reader.TryParse( text, out var document, out var error );
					var prefab = new ResourceSource { SourcePath = file.ResourcePath, Kv3 = document };
					if ( error is not null ) prefab.Diagnostics.Add( new AssetDiagnostic( AssetDiagnosticSeverity.Error, "parse-error", error.Message ) );
					return prefab;
				}

			case "vmat":
				{
					var material = MaterialReader.Parse( text, file.ResourcePath );
					foreach ( var (parameter, category) in material.Parameters )
					{
						CorpusReport.Count( report.MaterialParameters, parameter );
						report.MaterialParameterCategories.TryAdd( parameter, category );
					}
					foreach ( var texture in material.Textures )
					{
						CorpusReport.Count( report.TextureRoles, texture.Role );
						if ( texture.Role == MaterialTextureRole.Unknown ) CorpusReport.Count( report.UnknownTextureParameters, texture.Parameter );
					}
					if ( material.ShaderPath.Length > 0 ) CorpusReport.Count( report.Shaders, material.ShaderPath );
					return material;
				}

			case "vtex":
				{
					var texture = TextureReader.Parse( text, file.ResourcePath );
					CorpusReport.Count( report.TextureFormats, texture.Format.ToString() );
					return texture;
				}

			default:
				return ResourceReader.Parse( text, file.ResourcePath );
		}
	}
}

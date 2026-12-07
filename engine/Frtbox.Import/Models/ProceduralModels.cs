using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Frtbox.Assets.Paths;

namespace Frtbox.Import.Models;

// The file at the path stays as the stand-in for tools that only read files.
public static class ProceduralModels
{
	static readonly ConcurrentDictionary<string, Func<string, AssetImporter?, Task<ModelData>>> makers = new( StringComparer.Ordinal );

	public static void Register( string resourcePath, Func<string, ModelData> make ) => makers[AssetPath.Key( resourcePath )] = ( path, _ ) => Task.FromResult( make( path ) );

	public static void Register( string resourcePath, Func<string, AssetImporter?, Task<ModelData>> make ) => makers[AssetPath.Key( resourcePath )] = make;

	public static bool TryGet( string? resourcePath, [MaybeNullWhen( false )] out Func<string, AssetImporter?, Task<ModelData>> make ) => makers.TryGetValue( AssetPath.Key( resourcePath ?? "" ), out make );
}

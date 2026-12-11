using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Editor;

internal static class RemotePackageReferences
{
	static List<(string Package, Asset Asset)> sources;
	static readonly Stopwatch age = new();

#pragma warning disable CA2255 // In place before the editor asks for its first package is the point.
	[System.Runtime.CompilerServices.ModuleInitializer]
#pragma warning restore CA2255
	internal static void Register() => Api.DescribePackageReferences = Describe;

	internal static string Describe( string ident )
	{
		if ( Project.Current is null || !Package.TryParseIdentParts( ident, out var parts ) || Sources() is not { } found )
			return null;

		var assets = found
			.Where( x => Package.TryParseIdentParts( x.Package, out var p ) && string.Equals( p.org, parts.org, StringComparison.OrdinalIgnoreCase ) && string.Equals( p.package, parts.package, StringComparison.OrdinalIgnoreCase ) )
			.Select( x => x.Asset.RelativePath )
			.Distinct()
			.ToArray();

		if ( assets.Length == 0 ) return null;

		var listed = string.Join( ", ", assets.Take( 5 ) );
		return assets.Length > 5 ? $"{listed} and {assets.Length - 5} more" : listed;
	}

	// Walking every asset is slow, and a project asks for all of its packages at once. Collected on the main thread, which owns the resource index, as a package is asked for on any thread; given up when that thread doesn't get to it soon, as it may be waiting on the compile that asked
	static List<(string Package, Asset Asset)> Sources()
	{
		lock ( age )
		{
			if ( sources is not null && age.Elapsed.TotalSeconds <= 10 ) return sources;
		}

		var collected = new TaskCompletionSource<List<(string, Asset)>>( TaskCreationOptions.RunContinuationsAsynchronously );
		MainThread.Queue( () =>
		{
			try { collected.TrySetResult( Collect() ); }
			catch ( Exception e ) { collected.TrySetException( e ); }
		} );

		try
		{
			if ( !collected.Task.Wait( TimeSpan.FromSeconds( 3 ) ) ) return null;
		}
		catch ( AggregateException )
		{
			return null;
		}

		// Resources of the project's own types load once its code has compiled: a list from before then is short
		if ( !StartupLoadProject.IsLoading )
		{
			lock ( age )
			{
				sources = collected.Task.Result;
				age.Restart();
			}
		}

		return collected.Task.Result;
	}

	// Not CloudAsset.GetAssetReferenceSources, which reads every resource file again, warns about each it can't parse and rewrites the project's reference cache
	static List<(string Package, Asset Asset)> Collect()
	{
		var roots = Project.All.Where( x => x.Active && x.HasAssetsPath() ).Select( x => x.GetAssetsPath() ).Prepend( Project.Current.GetAssetsPath() )
			.Where( x => !string.IsNullOrEmpty( x ) ).Select( x => x.Replace( '\\', '/' ) ).ToArray();
		bool InProject( Asset asset ) => asset?.AbsolutePath is { } path && roots.Any( root => path.StartsWith( root, StringComparison.OrdinalIgnoreCase ) );

		var found = new List<(string, Asset)>();

		foreach ( var resource in ResourceLibrary.GetAll<GameResource>() )
		{
			var packages = resource.GetReferencedPackages();
			if ( !packages.Any() || AssetSystem.FindByPath( resource.ResourcePath ) is not { } asset || !InProject( asset ) ) continue;
			found.AddRange( packages.Select( x => (x, asset) ) );
		}

		foreach ( var asset in AssetSystem.All.Where( x => x.AssetType is { IsGameResource: false } && InProject( x ) ) )
		{
			if ( asset.GetPublishSettings( false )?.ProjectConfig is not { } config ) continue;
			found.AddRange( (config.EditorReferences ?? Enumerable.Empty<string>()).Concat( config.DistinctPackageReferences ?? Enumerable.Empty<string>() ).Select( x => (x, asset) ) );
		}

		return found;
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Frtbox.Import;
using Frtbox.Import.Models;

namespace Frtbox.Backend.Resources;

// Handed out before its import ends so a resource stage's one-at-a-time loads import side by side; a scene's load waits for those still pending.
internal sealed class ModelFactory : IResourceFactory
{
	internal static readonly Sandbox.Diagnostics.Logger Log = new( "Resources" );

	readonly Dictionary<string, (Task<ModelData> Task, long Started)> prefetched = new( StringComparer.OrdinalIgnoreCase );

	static readonly long Unclaimed = System.Diagnostics.Stopwatch.Frequency * 120;
	long lastSweep;

	public ResourceEntry Create( string path, Guid guid ) => new ModelEntry( path, guid, Start( path ) );

	internal Task<ModelData> Start( string path )
	{
		Task<ModelData> prefetch;
		lock ( prefetched )
		{
			prefetch = prefetched.Remove( path, out var entry ) ? entry.Task : null;
			Sweep();
		}
		return Load( path, prefetch );
	}

	static async Task<ModelData> Load( string path, Task<ModelData> started )
	{
		AssetImporter tried = null;
		var load = started;
		while ( true )
		{
			if ( load is null )
			{
				tried = Importers.Current;
				if ( tried is null ) return new ModelData { Path = path, IsError = true };
				load = tried.ModelAsync( path, ModelParts.All );
			}
			try { return Read( await load.ConfigureAwait( false ) ); }
			catch ( Exception e ) when ( e is ObjectDisposedException or OperationCanceledException && Importers.Current is { } next && next != tried ) { load = null; }
		}
	}

	static ModelData Read( ModelData model )
	{
		if ( model is { IsError: false } && ResourcesModule.MaterialsAhead ) ResourcesModule.Content?.BuildMaterialsAhead( model );
		return model;
	}

	// A prefetched import often finishes long before its entry is made: its materials start building when it does
	static async Task<ModelData> ReadAhead( Task<ModelData> import ) => Read( await import.ConfigureAwait( false ) );

	public void Prefetch( string path )
	{
		var importer = Importers.Current;
		if ( importer is null ) return;
		lock ( prefetched )
		{
			Sweep();
			if ( prefetched.ContainsKey( path ) ) return;
			prefetched[path] = (ReadAhead( importer.ModelAsync( path, ModelParts.All ) ), System.Diagnostics.Stopwatch.GetTimestamp());
		}
	}

	public bool IsReady( string path )
	{
		lock ( prefetched ) return !prefetched.TryGetValue( path, out var entry ) || entry.Task.IsCompleted;
	}

	void Sweep()
	{
		var now = System.Diagnostics.Stopwatch.GetTimestamp();
		if ( now - lastSweep < System.Diagnostics.Stopwatch.Frequency * 10 || prefetched.Count == 0 ) return;
		lastSweep = now;
		foreach ( var (path, entry) in prefetched.ToList() )
			if ( entry.Task.IsCompleted && now - entry.Started > Unclaimed ) prefetched.Remove( path );
	}
}

internal sealed class ModelEntry : ResourceEntry
{
	readonly ModelResource model;
	string[] sources = [];
	string[] missing = [];

	int rootsVersion = ResourceRoots.Version;

	readonly object loading = new();
	Task<ModelData> load;
	HashSet<string> held;

	public ModelEntry( string path, Guid guid, Task<ModelData> load ) : base( ResourceKind.Model, path, guid )
	{
		model = new ModelResource( path, guid, load );
		this.load = load;
		if ( load.IsCompleted )
		{
			FirstLoadEnded( load );
			return;
		}
		ResourceLibrary.BeginPending();
		load.ContinueWith( done =>
		{
			try { FirstLoadEnded( done ); }
			finally { ResourceLibrary.EndPending(); }
		}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
	}

	public ModelResource Model => model;

	public override INativeResource Resource => model;

	public override IReadOnlyCollection<string> Sources => sources;

	public override IReadOnlyCollection<string> Missing => missing;

	public override bool Pending => Volatile.Read( ref load ) is not null;

	public override void Hold( IReadOnlySet<string> files )
	{
		lock ( loading )
		{
			if ( load is not null )
			{
				(held ??= new( StringComparer.OrdinalIgnoreCase )).UnionWith( files );
				return;
			}
		}
		ResourceReloads.Recheck( this, files );
	}

	void FirstLoadEnded( Task<ModelData> done )
	{
		HashSet<string> recheck;
		lock ( loading )
		{
			if ( load != done ) return;
			var data = done.IsCompletedSuccessfully ? done.Result : new ModelData { Path = Path, IsError = true };
			Diagnose( data );
			Track( data );
			recheck = held;
			held = null;
			Volatile.Write( ref load, null );
		}
		if ( recheck is not null ) ResourceReloads.Recheck( this, recheck );
	}

	static void Diagnose( ModelData data )
	{
		if ( (data.IsError || data.Incomplete) && data.Warnings.Count > 0 ) ModelFactory.Log.Warning( data.Warnings[0] );
	}

	void Track( ModelData data )
	{
		var importer = Importers.Current;
		var full = importer?.Resolve( Path );
		sources = full is null ? [] : [full, .. data.InputFiles];
		missing = importer is null || Path.Length == 0 ? [] : full is null ? [Frtbox.Assets.Paths.AssetPath.Normalize( Path )] : [.. data.MissingFiles];
	}

	public override void Refresh()
	{
		if ( Pending || !model.LoadedWithError || rootsVersion == ResourceRoots.Version ) return;
		lock ( this )
		{
			if ( rootsVersion == ResourceRoots.Version ) return;
			Reload();
		}
	}

	protected override void Moved()
	{
		model.Path = Path;
		Reload();
	}

	public override void Reload()
	{
		rootsVersion = ResourceRoots.Version;
		var importer = Importers.Current;
		if ( importer is null ) return;

		var data = importer.Model( Path, ModelParts.All );
		Diagnose( data );
		lock ( loading )
		{
			model.Replace( data, data.IsError );
			Track( data );
			held = null;
			Volatile.Write( ref load, null );
		}
	}
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Frtbox.Assets.Paths;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Resources;

internal enum ResourceKind
{
	Model,
	Material,
	Texture,
	Shader,
	Physics,
}

// One entry per path for the process's life, as native's resource handles were, so every caller shares the object
internal abstract class ResourceEntry
{
	protected ResourceEntry( ResourceKind kind, string path, Guid guid )
	{
		Kind = kind;
		Path = path ?? "";
		Guid = guid;
	}

	public ResourceKind Kind { get; }

	public string Path { get; private set; }

	public Guid Guid { get; protected set; }

	// The object stays: every holder keeps it, as native's handle followed its GUID
	internal void MoveTo( string path )
	{
		Path = path ?? "";
		Moved();
	}

	protected virtual void Moved() => Reload();

	// Never replaced: holders keep it
	public abstract INativeResource Resource { get; }

	public bool Loaded => Resource?.IsLoaded ?? true;

	public virtual IReadOnlyCollection<string> Sources => [];

	public virtual IReadOnlyCollection<string> Missing => [];

	public virtual bool Pending => false;

	// Main thread
	public virtual void Hold( IReadOnlySet<string> files ) { }

	// Main thread
	public virtual void Reload() { }

	// Asked on every lookup, so it must be cheap: a missing file's stand-in loads again once the roots change, as native's resource system finds a missing resource once it appears
	public virtual void Refresh() { }
}

internal interface IResourceFactory
{
	// Never null: an error stand-in when it can't load. Called once per path, on the thread that asked.
	ResourceEntry Create( string path, Guid guid );

	// Any thread
	void Prefetch( string path ) { }

	bool IsReady( string path ) => true;
}

// A compiled name (models/a.vmdl_c) is its source's, which is what is loaded: compiled files are never read
internal static class ResourceLibrary
{
	sealed class Table
	{
		public readonly ConcurrentDictionary<string, ResourceEntry> ByKey = new( StringComparer.Ordinal );
		public readonly ConcurrentDictionary<string, object> Creating = new( StringComparer.Ordinal );
		public IResourceFactory Factory;
	}

	static readonly Table[] tables = Enum.GetValues<ResourceKind>().Select( _ => new Table() ).ToArray();
	static readonly ConditionalWeakTable<object, ResourceEntry> byObject = new();
	static int pending;

	public static string Key( string path ) => AssetPath.Key( path ?? "" );

	public static string Normalize( string path ) => AssetPath.Normalize( path ?? "" );

	public static void Register( ResourceKind kind, IResourceFactory factory ) => tables[(int)kind].Factory = factory;

	public static bool HasFactory( ResourceKind kind ) => tables[(int)kind].Factory is not null;

	public static int Pending => Volatile.Read( ref pending );

	internal static void BeginPending() => Interlocked.Increment( ref pending );

	internal static void EndPending() => Interlocked.Decrement( ref pending );

	public static string PathFor( string name, Guid guid )
	{
		if ( guid != Guid.Empty && ResourceGuids.PathOf( guid ) is { } current ) return current;
		return Normalize( name );
	}

	public static ResourceEntry Get( ResourceKind kind, string name, Guid guid )
	{
		var table = tables[(int)kind];
		var path = PathFor( name, guid );
		var key = Key( path );
		if ( table.ByKey.TryGetValue( key, out var found ) )
		{
			found.Refresh();
			return found;
		}

		if ( table.Factory is not { } factory ) return null;

		// Creating may wait (on an import, or on another thread's creation of it): nothing queued runs meanwhile
		using var noReentry = Core.NoReentry.Enter();

		// One creation per path: a second thread asking meanwhile waits for the first
		var gate = table.Creating.GetOrAdd( key, _ => new object() );
		ResourceEntry moved;
		lock ( gate )
		{
			if ( table.ByKey.TryGetValue( key, out found ) ) return found;
			if ( guid == Guid.Empty ) ResourceGuids.TryGetGuid( path, out guid );
			moved = Renamed( table, guid, key );
			if ( moved is null )
			{
				var created = factory.Create( path, guid );
				if ( created?.Resource is null ) return null;
				byObject.AddOrUpdate( created.Resource, created );
				table.ByKey[key] = created;
				table.Creating.TryRemove( key, out _ );
				return created;
			}

			table.ByKey.TryRemove( Key( moved.Path ), out _ );
			moved.MoveTo( path );
			table.ByKey[key] = moved;
			table.Creating.TryRemove( key, out _ );
		}

		// Managed code learns the new path as native told it: at once on the main thread, else queued there by GUID
		if ( Sandbox.ThreadSafe.IsMainThread ) ManagedCall.Resource.OnResourceReloaded( moved.Path, Handles.ToHandle( moved.Resource ) );
		else ManagedCall.Resource.OnResourcePathChanged( moved.Guid, moved.Path );
		return moved;
	}

	static ResourceEntry Renamed( Table table, Guid guid, string key )
	{
		if ( guid == Guid.Empty ) return null;
		foreach ( var entry in table.ByKey.Values )
		{
			if ( entry.Guid != guid || Key( entry.Path ) == key ) continue;
			if ( ResourceGuids.TryGetGuid( entry.Path, out var there ) && there == guid ) continue;
			return entry;
		}
		return null;
	}

	public static ResourceEntry EntryOf( object resource ) => resource is not null && byObject.TryGetValue( resource, out var e ) ? e : null;

	public static ResourceEntry Find( ResourceKind kind, string name ) =>
		tables[(int)kind].ByKey.TryGetValue( Key( name ), out var found ) ? found : null;

	public static IEnumerable<ResourceEntry> FindAll( string name )
	{
		var key = Key( name );
		foreach ( var table in tables )
			if ( table.ByKey.TryGetValue( key, out var found ) ) yield return found;
	}

	public static IEnumerable<ResourceEntry> All => tables.SelectMany( t => t.ByKey.Values );

	public static int Count( ResourceKind kind ) => tables[(int)kind].ByKey.Count;

	public static void Prefetch( ResourceKind kind, string name )
	{
		var table = tables[(int)kind];
		if ( table.Factory is null || string.IsNullOrWhiteSpace( name ) ) return;
		if ( table.ByKey.ContainsKey( Key( name ) ) ) return;
		table.Factory.Prefetch( Normalize( name ) );
	}

	public static bool IsReady( ResourceKind kind, string name )
	{
		var table = tables[(int)kind];
		if ( table.ByKey.TryGetValue( Key( name ), out var found ) ) return found.Loaded;
		return table.Factory?.IsReady( Normalize( name ) ) ?? true;
	}

	public static ResourceKind? KindOf( string path ) => AssetPath.Extension( AssetPath.StripCompiledSuffix( path ?? "" ) ) switch
	{
		"vmdl" => ResourceKind.Model,
		"vmat" => ResourceKind.Material,
		"vtex" or "png" or "jpg" or "jpeg" or "tga" or "psd" or "exr" or "hdr" or "bmp" or "webp" => ResourceKind.Texture,
		"shader" => ResourceKind.Shader,
		"vphys" => ResourceKind.Physics,
		_ => null,
	};
}

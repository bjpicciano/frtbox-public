using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Resources;

// As native's resource system did in tools and development builds
internal static class ResourceReloads
{
	static readonly ConcurrentQueue<string> changed = new();
	static readonly ConcurrentQueue<(ResourceEntry Entry, IReadOnlySet<string> Files)> rechecks = new();
	static readonly Dictionary<string, FileSystemWatcher> watchers = new( StringComparer.OrdinalIgnoreCase );
	static readonly object sync = new();
	static bool installed;

	public static event Action Reloading;

	public static event Action<IReadOnlySet<string>> SourcesChanged;

	internal static void Install()
	{
		lock ( sync )
		{
			if ( installed ) return;
			installed = true;
		}

		Core.Engine.FrameStarted += Apply;
		Core.Engine.ShuttingDown += StopWatching;
		FileSystem.FullFileSystem.Changed += Watch;
		Watch();
	}

	static void Watch()
	{
		if ( !installed ) return;
		var wanted = ResourceRoots.MountOrder().Select( r => r.FullPath ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		lock ( sync )
		{
			foreach ( var gone in watchers.Keys.Where( k => !wanted.Contains( k ) ).ToList() )
			{
				watchers[gone].Dispose();
				watchers.Remove( gone );
			}

			foreach ( var root in wanted.Where( w => !watchers.ContainsKey( w ) ) )
			{
				try
				{
					var watcher = new FileSystemWatcher( root ) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, InternalBufferSize = 64 * 1024 };
					watcher.Changed += ( _, e ) => SourceChanged( e.FullPath );
					watcher.Created += ( _, e ) => { ResourceRoots.FilesChanged(); SourceChanged( e.FullPath ); };
					watcher.Deleted += ( _, e ) => { ResourceRoots.FilesChanged(); SourceChanged( e.FullPath ); };
					watcher.Renamed += ( _, e ) => { ResourceRoots.FilesChanged(); SourceChanged( e.OldFullPath ); SourceChanged( e.FullPath ); };
					watcher.Error += ( _, _ ) => ResourceRoots.FilesChanged();
					watcher.EnableRaisingEvents = true;
					watchers[root] = watcher;
				}
				catch ( Exception e ) when ( e is IOException or ArgumentException or UnauthorizedAccessException )
				{
					Runtime.Log( $"resources: can't watch {root} for changes: {e.Message}" );
				}
			}
		}
	}

	static void StopWatching()
	{
		lock ( sync )
		{
			foreach ( var w in watchers.Values ) w.Dispose();
			watchers.Clear();
		}
	}

	static readonly ConcurrentDictionary<string, string> replacements = new( StringComparer.OrdinalIgnoreCase );
	static readonly ConcurrentQueue<string> replaced = new();

	// An editor's unsaved text of a source file (IAsset::SetInMemoryReplacement), which a loader that asks reads in place of the file; null takes it away.
	public static void Replace( string fullPath, string text )
	{
		fullPath = Path.GetFullPath( fullPath );
		if ( text is null ? !replacements.TryRemove( fullPath, out _ ) : replacements.TryGetValue( fullPath, out var known ) && known == text ) return;
		if ( text is not null ) replacements[fullPath] = text;
		replaced.Enqueue( fullPath );
	}

	public static string Replacement( string fullPath ) => replacements.IsEmpty ? null : replacements.GetValueOrDefault( Path.GetFullPath( fullPath ) );

	public static void SourceChanged( string fullPath )
	{
		if ( string.IsNullOrEmpty( fullPath ) || fullPath.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) return;
		changed.Enqueue( Path.GetFullPath( fullPath ) );
	}

	public static void Recheck( ResourceEntry entry, IReadOnlySet<string> files )
	{
		if ( files.Count > 0 ) rechecks.Enqueue( (entry, files) );
	}

	public static void Apply()
	{
		if ( changed.IsEmpty && rechecks.IsEmpty && replaced.IsEmpty ) return;

		var affected = new List<ResourceEntry>();
		var appearedAny = false;
		while ( rechecks.TryDequeue( out var held ) )
		{
			HashSet<string> heldAppeared = null;
			if ( !held.Entry.Pending && !affected.Contains( held.Entry ) && Affects( held.Entry, held.Files, ref heldAppeared ) ) affected.Add( held.Entry );
			appearedAny |= heldAppeared is { Count: > 0 };
		}

		if ( !changed.IsEmpty )
		{
			var files = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			while ( changed.TryDequeue( out var f ) ) files.Add( f );
			SourcesChanged?.Invoke( files );

			HashSet<string> appeared = null;
			foreach ( var r in ResourceLibrary.All )
			{
				if ( r.Pending ) r.Hold( files );
				else if ( !affected.Contains( r ) && Affects( r, files, ref appeared ) ) affected.Add( r );
			}
			appearedAny |= appeared is { Count: > 0 };
		}

		if ( affected.Count > 0 )
		{
			// A file written in place (a Git LFS checkout) raises no created event, which is what renews the roots' file lists
			if ( appearedAny ) ResourceRoots.FilesChanged();
			Reloading?.Invoke();
			foreach ( var resource in affected ) Reload( resource );
		}

		ApplyReplacements( affected );
	}

	// No file changed, so the importers and the roots' file lists stay as they are: only what reads the replaced file loads again
	static void ApplyReplacements( List<ResourceEntry> reloaded )
	{
		if ( replaced.IsEmpty ) return;
		var files = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		while ( replaced.TryDequeue( out var f ) ) files.Add( f );

		foreach ( var r in ResourceLibrary.All.ToList() )
		{
			if ( r.Pending ) r.Hold( files );
			else if ( !reloaded.Contains( r ) && r.Sources.Any( files.Contains ) ) Reload( r );
		}
	}

	static bool Affects( ResourceEntry r, IReadOnlySet<string> files, ref HashSet<string> appeared )
	{
		if ( r.Sources.Any( files.Contains ) ) return true;
		return r.Missing.Count > 0 && r.Missing.Any( ( appeared ??= Appeared( files ) ).Contains );
	}

	static HashSet<string> Appeared( IEnumerable<string> files )
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in files )
			if ( File.Exists( file ) && ResourceRoots.Locate( file ) is { } name ) names.Add( Frtbox.Assets.Paths.AssetPath.Normalize( name ) );
		return names;
	}

	public static void Reload( string name )
	{
		var affected = ResourceLibrary.FindAll( name ).ToList();
		if ( affected.Count == 0 ) return;
		Reloading?.Invoke();
		foreach ( var resource in affected ) Reload( resource );
	}

	static void Reload( ResourceEntry resource )
	{
		try { resource.Reload(); }
		catch ( Exception e ) when ( !BindingSet.Strict )
		{
			Runtime.Log( $"resources: reloading {resource.Path} failed: {e.Message}" );
			return;
		}

		ManagedCall.Resource.OnResourceReloaded( resource.Path, Handles.ToHandle( resource.Resource ) );
	}
}

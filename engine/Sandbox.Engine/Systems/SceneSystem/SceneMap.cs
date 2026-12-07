using Borealis.Source2;
using Borealis.Source2.Models;
using NativeEngine;
using System.Threading;

namespace Sandbox;

/// <summary>
/// Map geometry that can be rendered within a <see cref="SceneWorld"/>.
/// </summary>
public sealed partial class SceneMap : IValid
{
	/// <summary>
	/// The scene world this map belongs to.
	/// </summary>
	public SceneWorld World { get; internal set; }

	/// <summary>
	/// The map's visibility for network culling (<see cref="Scene.IsBBoxVisibleToConnection"/>), read from its compiled
	/// world (<c>world_visibility.vvis</c>) only by whoever checks connections (the host): in the background once it hosts
	/// (<see cref="PrefetchVisibility"/>), or else the first time it's asked for. Null when the map has none, and then
	/// everything is visible. Rendering doesn't read it.
	/// </summary>
	internal WorldVisibility Visibility
	{
		get
		{
			if ( visibilityRead ) return visibility;
			visibility = visibilityTask is { } task ? task.GetAwaiter().GetResult() : ReadVisibility();
			visibilityTask = null;
			visibilityRead = true;
			return visibility;
		}
	}

	/// <summary>Start reading <see cref="Visibility"/> on a worker, if nothing has yet, so the first check doesn't wait for it.</summary>
	internal void PrefetchVisibility()
	{
		if ( visibilityRead || visibilityTask is not null ) return;
		visibilityTask = Task.Run( ReadVisibility );
	}

	/// <summary>Where the map is placed, which <see cref="Visibility"/> is relative to.</summary>
	internal Vector3 Origin { get; private set; }

	WorldVisibility visibility;
	bool visibilityRead;
	Task<WorldVisibility> visibilityTask;


	/// <summary>
	/// The map's world geometry, read from its compiled world by Borealis.Source2: Borealis.Vulkan draws it, and traces hit it.
	/// </summary>
	internal MapGeometry Geometry { get; private set; }

	// The name the map's VPK was mounted under for native resources, while the map holds it
	string mountedVpk;

	/// <summary>
	/// Is the map valid.
	/// </summary>
	public bool IsValid => Geometry is not null;

	/// <summary>
	/// Bounds of the map.
	/// </summary>
	public BBox Bounds => IsValid ? Geometry.Bounds : default;

	public Vector3 WorldOrigin
	{
		set
		{
			if ( !IsValid )
				return;

			Origin = value;
			Geometry.Origin = value;
		}
	}

	/// <summary>
	/// cs_assault
	/// </summary>
	public string MapName { get; private set; }

	/// <summary>
	/// maps/davej/cs_assault
	/// </summary>
	public string MapFolder { get; private set; }

	private SceneMap()
	{
	}

	/// <summary>
	/// Create a scene map within a scene world.
	/// </summary>
	public SceneMap( SceneWorld sceneWorld, string map ) : this( sceneWorld, map, null )
	{
	}

	/// <summary>
	/// Create a scene map within a scene world.
	/// </summary>
	internal SceneMap( SceneWorld sceneWorld, string map, MapLoader loader )
	{
		using ( CpuCreateWorld.Start() )
		{
			if ( !CreateWorld( sceneWorld, map, loader is null ? 0 : loader.WorldOrigin ) )
				return;
		}

		using var cpu = CpuCreateEntities.Start();
		CreateEntities( loader );
	}

	static readonly ProfileScope CpuCreateWorld = new( "SceneMap.CreateWorld" );
	static readonly ProfileScope CpuCreateEntities = new( "SceneMap.CreateEntities" );
	static readonly ProfileScope CpuMount = new( "SceneMap.MountVpk" );
	static readonly ProfileScope CpuAddContent = new( "SceneMap.AddMapContent" );
	static readonly ProfileScope CpuReadWorld = new( "SceneMap.ReadWorld" );
	static readonly ProfileScope CpuGeometry = new( "SceneMap.Geometry" );

	/// <summary>
	/// Invoked when a map file is updated (re-compiled in Hammer.)
	/// </summary>
	internal static Action<string> OnMapUpdated;

	private void CreateEntities( MapLoader loader )
	{
		// No entities: they come from a compiled map's entity lump, which isn't read
	}

	/// <summary>
	/// Name the map. Its compiled world is not read (f&amp;rtbox loads content from source only), so the map stays invalid.
	/// </summary>
	private bool CreateWorld( SceneWorld sceneWorld, string map, Vector3 origin )
	{
		Assert.IsValid( sceneWorld );

		MapFolder = System.IO.Path.ChangeExtension( map, null );

		// The map's name is its path without maps/ at the start
		map = System.IO.Path.ChangeExtension( map, null );
		map = map.TrimStart( '\\', '/', ' ' );
		if ( map.StartsWith( "maps/" ) ) map = map[5..];

		if ( string.IsNullOrWhiteSpace( map ) )
			return false;

		MapName = map;
		Origin = origin;

		// f&rtbox loads content from source only: a map compiled into a VPK is not read
		Log.Warning( $"{this}: map {MapName} is a compiled map, which f&rtbox doesn't load" );
		return false;
	}
	/// <summary>
	/// Read <see cref="Visibility"/>: <c>world_visibility.vvis_c</c> from the map's VPK, or loose beside it.
	/// </summary>
	WorldVisibility ReadVisibility()
	{
		if ( !IsValid ) return null;

		// Compiled visibility isn't read: everything is visible to every connection
		return null;
	}
	/// <summary>
	/// Create scene map asynchronously for when large maps take time to load.
	/// </summary>
	public static Task<SceneMap> CreateAsync( SceneWorld sceneWorld, string map, CancellationToken cancelToken = default )
	{
		return CreateAsync( sceneWorld, map, null, cancelToken );
	}

	/// <summary>
	/// Create scene map asynchronously for when large maps take time to load. The world is read at once: there's nothing
	/// to wait for.
	/// </summary>
	internal static Task<SceneMap> CreateAsync( SceneWorld sceneWorld, string map, MapLoader loader, CancellationToken cancelToken = default )
	{
		cancelToken.ThrowIfCancellationRequested();

		var sceneMap = new SceneMap();
		if ( !sceneMap.CreateWorld( sceneWorld, map, loader?.WorldOrigin ?? default ) )
			return Task.FromResult<SceneMap>( null );

		sceneMap.CreateEntities( loader );
		return Task.FromResult( sceneMap );
	}

	/// <summary>
	/// Delete this scene map. You shouldn't access it anymore.
	/// </summary>
	public void Delete()
	{
		if ( World.IsValid() )
		{
			World.RemoveSceneMap( this );
			World = null;
		}

		// Borealis's views take the objects out when they next see the map gone from its scene world
		Geometry = null;
		if ( mountedVpk is not null )
		{
			EngineGlue.UnmountWorldVPK( mountedVpk );
			mountedVpk = null;
		}

		// A read still going finishes on its own, and nothing keeps what it reads
		visibility = null;
		visibilityRead = true;
		visibilityTask = null;
	}
}

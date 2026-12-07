using NativeEngine;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using NVector3 = System.Numerics.Vector3;

namespace Sandbox.Navigation;

// A game whose scene has no usable bake generates its navmesh on every load, seconds of every core. What it generated is kept
// as a bake beside the engine, under the digest of every triangle the build reads and of what else shapes it, and that bake
// is loaded instead while the digest holds. The editor is left out: it bakes such a scene into the scene itself.
public sealed partial class NavMesh
{
	private const int DerivedFormat = 1;
	private const int DigestSize = 32;

	private static bool DerivedBakes => !Application.IsUnitTest && Environment.GetEnvironmentVariable( "FRTBOX_NAVMESH_CACHE" ) != "0";

	private static readonly System.Text.Json.JsonSerializerOptions fields = new() { IncludeFields = true };

	private static string DerivedFolder => EngineFileSystem.Root.GetFullPath( "/.source2/cache/frtbox/navmesh" );

	// The digest to keep the generated mesh under, when it is generated
	private byte[] derivedDigest;
	private string derivedPath;
	private int derivedFailures;

	// The mesh a kept bake gave, whose tiles stand for the world it was kept for alone
	private Nav.NavMesh derivedMesh;

	// Before tiles are marked: a kept bake for this world goes in as the scene's bake would. False once the load is no longer current
	private async Task<bool> LoadDerivedBake( PhysicsWorld world, long generation )
	{
		await LoadDerivedBake( world );
		return generation == Generation && !disposed;
	}

	private async Task LoadDerivedBake( PhysicsWorld world )
	{
		derivedDigest = null;
		derivedPath = null;

		// A load since (an additive one) brings geometry the kept tiles don't have
		if ( derivedMesh is not null && live?.Mesh == derivedMesh ) bakedTiles = null;
		derivedMesh = null;

		if ( bakedTiles is not null || !DerivedBakes || scene is null || scene.IsEditor || !IsEnabled ) return;

		var identity = scene.Source?.ResourcePath ?? scene.Name;
		if ( string.IsNullOrEmpty( identity ) ) return;

		long generation = Generation;
		UpdateBounds( world );
		var digest = GeometryDigest( world );
		var path = Path.Combine( DerivedFolder, $"{Convert.ToHexString( SHA256.HashData( System.Text.Encoding.UTF8.GetBytes( identity ) ) )[..24]}.nav" );

		byte[] kept = null;
		try
		{
			if ( File.Exists( path ) ) kept = await File.ReadAllBytesAsync( path );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
		await GameTask.MainThread();
		if ( generation != Generation || disposed ) return;

		if ( kept is not null && kept.Length > DigestSize && kept.AsSpan( 0, DigestSize ).SequenceEqual( digest ) )
		{
			await LoadFromBakedData( kept[DigestSize..] );
			if ( bakedTiles is not null )
			{
				derivedMesh = live?.Mesh;
				return;
			}
		}

		derivedDigest = digest;
		derivedPath = path;
		derivedFailures = failedBuilds;
	}

	// Once every tile is built: the mesh as a bake, beside the engine
	private async Task KeepDerivedBake( PhysicsWorld world )
	{
		var digest = derivedDigest;
		var path = derivedPath;
		derivedDigest = null;
		derivedPath = null;
		// Only the mesh the load built: a tile that failed would be kept as empty for as long as the digest holds, and one changed since isn't of this world
		if ( digest is null || failedBuilds != derivedFailures || IsDirty || next is not null || live is null || live.Mesh.PendingTiles > 0 ) return;

		// The tiles read the world over frames after the digest was taken: what they read must be what it says
		if ( !world.IsValid() || !GeometryDigest( world ).AsSpan().SequenceEqual( digest ) ) return;

		long generation = Generation;
		try
		{
			var data = await BakeDataToBytes();
			if ( data is null || generation != Generation || disposed ) return;

			await Task.Run( () =>
			{
				Directory.CreateDirectory( Path.GetDirectoryName( path ) );
				var temporary = $"{path}.{Environment.ProcessId}.tmp";
				try
				{
					using ( var file = File.Create( temporary ) )
					{
						file.Write( digest );
						file.Write( data );
					}
					File.Move( temporary, path, true );
				}
				finally
				{
					if ( File.Exists( temporary ) ) File.Delete( temporary );
				}
			} );
		}
		catch ( Exception e )
		{
			Log.Warning( $"NavMesh: couldn't keep the generated navmesh: {e.Message}" );
		}
	}

	// Each body's triangles as the build reads them, in its own space, with where it is; bodies in any order
	private unsafe byte[] GeometryDigest( PhysicsWorld world )
	{
		var bodies = new List<byte[]>();
		var shapeVertices = CUtlVectorVector.Create( 0, 512 );
		var shapeIndices = CUtlVectorUInt32.Create( 0, 1024 );
		try
		{
			foreach ( var body in world.Bodies )
			{
				if ( !body.IsValid() || !IsBodyRelevantForNavmesh( body ) ) continue;

				using var hash = IncrementalHash.CreateHash( HashAlgorithmName.SHA256 );
				var transform = body.Transform;
				Span<float> place = [transform.Position.x, transform.Position.y, transform.Position.z, transform.Rotation.x, transform.Rotation.y, transform.Rotation.z, transform.Rotation.w, transform.Scale.x, transform.Scale.y, transform.Scale.z];
				hash.AppendData( MemoryMarshal.AsBytes( place ) );

				foreach ( var shape in body.Shapes )
				{
					if ( !shape.IsValid() || shape._shape is not PhysicsShape3d { native: var native } ) continue;
					shapeVertices.SetCount( 0 );
					shapeIndices.SetCount( 0 );
					native.GetTriangulationForNavmesh( shapeVertices, shapeIndices, Bounds );

					// Read in place, before the vectors change again
					int vertexCount = shapeVertices.Count();
					int indexCount = shapeIndices.Count();
					Span<int> counts = [vertexCount, indexCount];
					hash.AppendData( MemoryMarshal.AsBytes( counts ) );
					hash.AppendData( MemoryMarshal.AsBytes( new ReadOnlySpan<NVector3>( (void*)shapeVertices.Base(), vertexCount ) ) );
					hash.AppendData( MemoryMarshal.AsBytes( new ReadOnlySpan<uint>( (void*)shapeIndices.Base(), indexCount ) ) );
				}

				bodies.Add( hash.GetHashAndReset() );
			}
		}
		finally
		{
			shapeIndices.DeleteThis();
			shapeVertices.DeleteThis();
		}

		bodies.Sort( ( a, b ) => a.AsSpan().SequenceCompareTo( b ) );

		using var all = IncrementalHash.CreateHash( HashAlgorithmName.SHA256 );
		var settings = CreateSettings();
		var shaping = $"{DerivedFormat}|{BakeVersion}|{typeof( Nav.NavMesh ).Assembly.ManifestModule.ModuleVersionId}|{typeof( NavMesh ).Assembly.ManifestModule.ModuleVersionId}|{System.Text.Json.JsonSerializer.Serialize( settings, fields )}|{System.Text.Json.JsonSerializer.Serialize( CreateLinkSettings( settings ), fields )}|{GenerateLinks}|{IncludeStaticBodies}|{IncludeKeyframedBodies}|{CustomBounds}|{Bounds}";
		all.AppendData( System.Text.Encoding.UTF8.GetBytes( shaping ) );
		foreach ( var body in bodies ) all.AppendData( body );
		return all.GetHashAndReset();
	}
}

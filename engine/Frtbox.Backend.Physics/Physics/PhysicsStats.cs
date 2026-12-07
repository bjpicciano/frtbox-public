using System.Diagnostics;
using System.Linq;

namespace Frtbox.Backend.Physics;

internal static class PhysicsStats
{
	static readonly object gate = new();
	static readonly List<double> stepMs = [];

	public static int Steps { get; private set; }
	public static int Substeps { get; private set; }
	public static int Bodies { get; private set; }
	public static double FlushMs { get; private set; }
	public static double SolveMs { get; private set; }
	public static double TotalMs { get; private set; }

	internal static void Record( int bodies, int substeps, long flush, long solve, long total )
	{
		lock ( gate )
		{
			Steps++;
			Substeps += substeps;
			Bodies = Math.Max( Bodies, bodies );
			FlushMs += Ms( flush );
			SolveMs += Ms( solve );
			TotalMs += Ms( total );
			if ( stepMs.Count < 100_000 ) stepMs.Add( Ms( total ) );
		}
	}

	public static void Reset()
	{
		lock ( gate )
		{
			Steps = Substeps = Bodies = 0;
			FlushMs = SolveMs = TotalMs = 0;
			stepMs.Clear();
		}
	}

	public static string Summary()
	{
		lock ( gate )
		{
			if ( Steps == 0 ) return "no steps";
			var sorted = stepMs.ToArray();
			Array.Sort( sorted );
			double Percentile( double p ) => sorted[Math.Min( sorted.Length - 1, (int)(sorted.Length * p) )];
			return $"{Steps} steps ({Substeps} substeps), up to {Bodies} bodies: mean {TotalMs / Steps:0.000} ms (flush {FlushMs / Steps:0.000}, Box3D {SolveMs / Steps:0.000}, module {(TotalMs - FlushMs - SolveMs) / Steps:0.000}), median {Percentile( 0.5 ):0.000} ms, p99 {Percentile( 0.99 ):0.000} ms, max {sorted[^1]:0.000} ms";
		}
	}

	static double Ms( long ticks ) => ticks * 1000.0 / Stopwatch.Frequency;

	static readonly int[] added = new int[6], created = new int[6];
	static readonly long[] createTicks = new long[6];
	static int hulls, flushes, meshes, meshTriangles;
	static long meshTicks, mapTicks;
	static long hullTicks, flushTicks, longestFlush;

	internal static void ShapeAdded( ShapeKind kind ) => Interlocked.Increment( ref added[(int)kind] );

	static int sphereFallbacks, withoutCollider, mirrored, flattened;
	static readonly Dictionary<string, int> fallbackReasons = [];

	static int simplifiedHulls;

	internal static void HullSimplified() => Interlocked.Increment( ref simplifiedHulls );

	internal static void SphereFallback( string reason )
	{
		Interlocked.Increment( ref sphereFallbacks );
		lock ( gate ) fallbackReasons[reason] = fallbackReasons.GetValueOrDefault( reason ) + 1;
	}
	internal static void NoCollider() => Interlocked.Increment( ref withoutCollider );

	internal static void Placed( Vector3 scale )
	{
		if ( scale.x == 0 || scale.y == 0 || scale.z == 0 ) Interlocked.Increment( ref flattened );
		else if ( scale.x < 0 || scale.y < 0 || scale.z < 0 ) Interlocked.Increment( ref mirrored );
	}

	internal static void HullBuilt( long ticks )
	{
		Interlocked.Increment( ref hulls );
		Interlocked.Add( ref hullTicks, ticks );
	}

	internal static void MeshBuilt( int triangles, long build, long map )
	{
		lock ( gate )
		{
			meshes++;
			meshTriangles += triangles;
			meshTicks += build;
			mapTicks += map;
		}
	}

	internal static void ShapeCreated( ShapeKind kind, long ticks )
	{
		Interlocked.Increment( ref created[(int)kind] );
		Interlocked.Add( ref createTicks[(int)kind], ticks );
	}

	internal static void Flushed( long ticks )
	{
		lock ( gate )
		{
			flushes++;
			flushTicks += ticks;
			longestFlush = Math.Max( longestFlush, ticks );
		}
	}

	public static string ShapeSummary()
	{
		lock ( gate )
		{
			var parts = Enum.GetValues<ShapeKind>().Where( k => added[(int)k] > 0 || created[(int)k] > 0 )
				.Select( k => $"{k} {added[(int)k]} added, {created[(int)k]} created in {Ms( createTicks[(int)k] ):0.0} ms" );
			return $"shapes: {string.Join( "; ", parts )}; Box3D creation {Ms( createTicks.Sum() ):0.0} ms in all; {hulls} hulls computed in {Ms( hullTicks ):0.0} ms ({simplifiedHulls} simplified to the half-edge limit); {meshes} Box3D meshes ({meshTriangles} triangles) built in {Ms( meshTicks ):0.0} ms and mapped in {Ms( mapTicks ):0.0} ms; {flushes} flushes, {Ms( flushTicks ):0.0} ms in all, longest {Ms( longestFlush ):0.0} ms; {sphereFallbacks} bounding-sphere fallbacks{(fallbackReasons.Count > 0 ? " (" + string.Join( ", ", fallbackReasons.Select( r => $"{r.Value} {r.Key}" ) ) + ")" : "")}, {withoutCollider} shapes without a Box3D collider, {mirrored} mirrored and {flattened} zero-scale hull or mesh placements";
		}
	}
}

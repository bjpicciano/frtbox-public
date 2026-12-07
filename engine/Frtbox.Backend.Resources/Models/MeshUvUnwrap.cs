using System;
using System.Collections.Generic;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Core;
using NativeEngine;
using Sandbox;

namespace Frtbox.Backend.Resources;

// Least squares conformal maps (Lévy et al. 2002), two vertices pinned per connected part, solved by conjugate gradients.
internal sealed unsafe partial class ModelMeshQueries
{
	void IMeshGlueStatic.GenerateUVsForTriangles( int nNumVertices, IntPtr VertexPositions, int nNumTriangles, IntPtr pTriangleVertexIndices, IntPtr pTriangleFaceIds,
		GenerateUVsMode_t nGenerationMode, AlignEdgeUV_t nEdgeAlignMode, int nAlignEdgeVertexIndexA, int nAlignEdgeVertexIndexB, ICUtlVectorVector pOutVertexUVs )
	{
		if ( pOutVertexUVs is not UtlVectorVector output || nNumVertices <= 0 || VertexPositions == IntPtr.Zero ) return;
		var positions = new ReadOnlySpan<Vector3>( (void*)VertexPositions, nNumVertices ).ToArray();
		var indices = nNumTriangles > 0 && pTriangleVertexIndices != IntPtr.Zero ? new ReadOnlySpan<uint>( (void*)pTriangleVertexIndices, nNumTriangles * 3 ).ToArray() : [];
		var uvs = MeshUvUnwrap.Unwrap( positions, indices, nGenerationMode, nEdgeAlignMode, nAlignEdgeVertexIndexA, nAlignEdgeVertexIndexB );
		foreach ( var uv in uvs ) output.Items.Add( new Vector3( uv.x, uv.y, 0 ) );
	}
}

internal static class MeshUvUnwrap
{
	public static Vector2[] Unwrap( Vector3[] positions, uint[] indices, GenerateUVsMode_t mode, AlignEdgeUV_t align, int alignA, int alignB )
	{
		var n = positions.Length;
		var uvs = new Vector2[n];

		var triangles = new List<(int A, int B, int C)>();
		for ( int t = 0; t + 2 < indices.Length; t += 3 )
		{
			if ( indices[t] >= n || indices[t + 1] >= n || indices[t + 2] >= n ) continue;
			int a = (int)indices[t], b = (int)indices[t + 1], c = (int)indices[t + 2];
			if ( a == b || b == c || a == c ) continue;
			triangles.Add( (a, b, c) );
		}

		var parent = new int[n];
		for ( int i = 0; i < n; i++ ) parent[i] = i;
		int Root( int i ) { while ( parent[i] != i ) i = parent[i] = parent[parent[i]]; return i; }
		foreach ( var (a, b, c) in triangles ) { parent[Root( b )] = Root( a ); parent[Root( c )] = Root( a ); }

		var used = new bool[n];
		foreach ( var (a, b, c) in triangles ) used[a] = used[b] = used[c] = true;

		var parts = new Dictionary<int, List<int>>();
		for ( int i = 0; i < n; i++ )
		{
			if ( !used[i] ) continue;
			var r = Root( i );
			if ( !parts.TryGetValue( r, out var list ) ) parts[r] = list = [];
			list.Add( i );
		}

		var aligned = align != AlignEdgeUV_t.None && (uint)alignA < (uint)n && (uint)alignB < (uint)n && alignA != alignB && used[alignA] && used[alignB] && Root( alignA ) == Root( alignB );
		var axis = align == AlignEdgeUV_t.V ? new Vector2( 0, 1 ) : new Vector2( 1, 0 );

		var pinned = new Dictionary<int, Vector2>();
		foreach ( var (root, vertices) in parts )
		{
			int p, q;
			if ( aligned && Root( alignA ) == root ) (p, q) = (alignA, alignB);
			else (p, q) = Farthest( positions, vertices );
			if ( p == q ) { pinned[p] = Vector2.Zero; continue; }
			pinned[p] = Vector2.Zero;
			pinned[q] = axis * Math.Max( positions[p].Distance( positions[q] ), 1e-4f );
		}

		Solve( positions, triangles, pinned, uvs );

		float offset = 0;
		foreach ( var (_, vertices) in parts )
		{
			var (min, max) = Bounds( uvs, vertices );
			foreach ( var v in vertices ) uvs[v] = uvs[v] - min + new Vector2( offset, 0 );
			offset += max.x - min.x + (parts.Count > 1 ? (max.x - min.x + max.y - min.y) * 0.05f : 0);
		}

		if ( mode == GenerateUVsMode_t.Lscm || parts.Count == 0 ) return uvs;

		var all = new List<int>();
		foreach ( var vertices in parts.Values ) all.AddRange( vertices );

		if ( mode == GenerateUVsMode_t.LscmBestFitSquare && !aligned ) RotateToSmallestSquare( uvs, all );

		var (lo, hi) = Bounds( uvs, all );
		var size = Math.Max( hi.x - lo.x, hi.y - lo.y );
		if ( size <= 0 ) return uvs;
		foreach ( var v in all ) uvs[v] = (uvs[v] - lo) / size;
		return uvs;
	}

	static (int, int) Farthest( Vector3[] positions, List<int> vertices )
	{
		int p = vertices[0], q = p;
		for ( int pass = 0; pass < 2; pass++ )
		{
			var from = positions[pass == 0 ? vertices[0] : q];
			float best = -1;
			foreach ( var v in vertices )
			{
				var d = from.DistanceSquared( positions[v] );
				if ( d > best ) { best = d; if ( pass == 0 ) q = v; else p = v; }
			}
		}
		return (q, p);
	}

	// Real form of each triangle's complex row: [Re W, -Im W | Im W, Re W] over the (u, v) unknowns, in the triangle's plane scaled by 1/sqrt(2 area).
	static void Solve( Vector3[] positions, List<(int A, int B, int C)> triangles, Dictionary<int, Vector2> pinned, Vector2[] uvs )
	{
		var n = positions.Length;
		var free = new int[n];
		var unknowns = 0;
		for ( int i = 0; i < n; i++ ) free[i] = pinned.ContainsKey( i ) ? -1 : unknowns++;
		foreach ( var (v, uv) in pinned ) uvs[v] = uv;
		if ( unknowns == 0 ) return;

		var rows = new List<(int[] Vertex, double[] Re, double[] Im)>( triangles.Count );
		foreach ( var (a, b, c) in triangles )
		{
			Vector3 p0 = positions[a], p1 = positions[b], p2 = positions[c];
			var e1 = p1 - p0;
			var e2 = p2 - p0;
			var normal = Vector3.Cross( e1, e2 );
			var area2 = normal.Length;
			if ( area2 < 1e-12f || e1.Length < 1e-9f ) continue;
			var x = e1.Normal;
			var y = Vector3.Cross( normal / area2, x );
			double x1 = e1.Length, x2 = Vector3.Dot( e2, x ), y2 = Vector3.Dot( e2, y );
			var s = 1 / Math.Sqrt( area2 );
			// Corners (0,0), (x1,0), (x2,y2): W0 = p2 - p1, W1 = p0 - p2, W2 = p1 - p0
			rows.Add( ([a, b, c], [(x2 - x1) * s, -x2 * s, x1 * s], [y2 * s, -y2 * s, 0]) );
		}

		double[] Multiply( double[] u, double[] v )
		{
			var result = new double[rows.Count * 2];
			for ( int r = 0; r < rows.Count; r++ )
			{
				var (vertex, re, im) = rows[r];
				double real = 0, imag = 0;
				for ( int k = 0; k < 3; k++ )
				{
					var j = vertex[k];
					real += re[k] * u[j] - im[k] * v[j];
					imag += im[k] * u[j] + re[k] * v[j];
				}
				result[r * 2] = real;
				result[r * 2 + 1] = imag;
			}
			return result;
		}

		// Aᵀ y, restricted to the free unknowns: (u part, v part) packed as [u_free..., v_free...]
		double[] Transpose( double[] y )
		{
			var g = new double[unknowns * 2];
			for ( int r = 0; r < rows.Count; r++ )
			{
				var (vertex, re, im) = rows[r];
				double real = y[r * 2], imag = y[r * 2 + 1];
				for ( int k = 0; k < 3; k++ )
				{
					var f = free[vertex[k]];
					if ( f < 0 ) continue;
					g[f] += re[k] * real + im[k] * imag;
					g[unknowns + f] += -im[k] * real + re[k] * imag;
				}
			}
			return g;
		}

		(double[] U, double[] V) Expand( double[] packed, bool withPins )
		{
			var u = new double[n];
			var v = new double[n];
			for ( int i = 0; i < n; i++ )
			{
				if ( free[i] >= 0 ) { u[i] = packed[free[i]]; v[i] = packed[unknowns + free[i]]; }
				else if ( withPins ) { u[i] = uvs[i].x; v[i] = uvs[i].y; }
			}
			return (u, v);
		}

		double[] Normal( double[] packed )
		{
			var (u, v) = Expand( packed, false );
			return Transpose( Multiply( u, v ) );
		}

		// b = -Aᵀ A_pinned x_pinned
		var (pu, pv) = Expand( new double[unknowns * 2], true );
		var rhs = Transpose( Multiply( pu, pv ) );
		for ( int i = 0; i < rhs.Length; i++ ) rhs[i] = -rhs[i];

		var solution = new double[unknowns * 2];
		var residual = (double[])rhs.Clone();
		var direction = (double[])residual.Clone();
		double Dot( double[] a, double[] b ) { double d = 0; for ( int i = 0; i < a.Length; i++ ) d += a[i] * b[i]; return d; }
		var rr = Dot( residual, residual );
		var tolerance = Math.Max( rr, 1e-30 ) * 1e-20;
		for ( int iteration = 0; iteration < unknowns * 4 + 50 && rr > tolerance; iteration++ )
		{
			var ad = Normal( direction );
			var dad = Dot( direction, ad );
			if ( dad <= 0 ) break;
			var alpha = rr / dad;
			for ( int i = 0; i < solution.Length; i++ ) { solution[i] += alpha * direction[i]; residual[i] -= alpha * ad[i]; }
			var next = Dot( residual, residual );
			var beta = next / rr;
			rr = next;
			for ( int i = 0; i < direction.Length; i++ ) direction[i] = residual[i] + beta * direction[i];
		}

		for ( int i = 0; i < n; i++ )
		{
			if ( free[i] < 0 ) continue;
			var u = solution[free[i]];
			var v = solution[unknowns + free[i]];
			uvs[i] = double.IsFinite( u ) && double.IsFinite( v ) ? new Vector2( (float)u, (float)v ) : Vector2.Zero;
		}
	}

	static (Vector2 Min, Vector2 Max) Bounds( Vector2[] uvs, List<int> vertices )
	{
		var min = new Vector2( float.MaxValue );
		var max = new Vector2( float.MinValue );
		foreach ( var v in vertices ) { min = Vector2.Min( min, uvs[v] ); max = Vector2.Max( max, uvs[v] ); }
		return (min, max);
	}

	static void RotateToSmallestSquare( Vector2[] uvs, List<int> vertices )
	{
		float bestAngle = 0, bestSize = float.MaxValue;
		for ( int degree = 0; degree < 90; degree++ )
		{
			var r = degree * MathF.PI / 180;
			float cos = MathF.Cos( r ), sin = MathF.Sin( r );
			float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
			foreach ( var v in vertices )
			{
				var p = uvs[v];
				float x = p.x * cos - p.y * sin, y = p.x * sin + p.y * cos;
				minX = MathF.Min( minX, x ); maxX = MathF.Max( maxX, x );
				minY = MathF.Min( minY, y ); maxY = MathF.Max( maxY, y );
			}
			var size = MathF.Max( maxX - minX, maxY - minY );
			if ( size < bestSize - 1e-6f ) { bestSize = size; bestAngle = r; }
		}

		float c = MathF.Cos( bestAngle ), s = MathF.Sin( bestAngle );
		foreach ( var v in vertices )
		{
			var p = uvs[v];
			uvs[v] = new Vector2( p.x * c - p.y * s, p.x * s + p.y * c );
		}
	}
}

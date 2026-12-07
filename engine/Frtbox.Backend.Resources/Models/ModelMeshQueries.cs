using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Backend.Bindings;
using Frtbox.Import.Meshes;
using Sandbox;

namespace Frtbox.Backend.Resources;

internal sealed unsafe partial class ModelMeshQueries : IMeshGlueStatic
{
	static List<MeshSurface> DrawCalls( IIModel model ) => model is ModelResource m
		? [.. m.Data.VisibleMeshes().SelectMany( i => m.Data.Meshes[i].Surfaces.Select( s => s.Geometry ) )]
		: [];

	static MeshSurface Surface( IIModel model, int mesh, int drawCall )
	{
		if ( model is not ModelResource m || mesh < 0 || mesh >= m.Data.Meshes.Count ) return null;
		var surfaces = m.Data.Meshes[mesh].Surfaces;
		return drawCall >= 0 && drawCall < surfaces.Count ? surfaces[drawCall].Geometry : null;
	}

	static Vertex ToVertex( MeshSurface s, int i )
	{
		var p = s.Positions[i];
		var v = new Vertex( new Vector3( p.X, p.Y, p.Z ) );
		if ( i < s.Normals.Length ) v.Normal = new Vector3( s.Normals[i].X, s.Normals[i].Y, s.Normals[i].Z );
		if ( i < s.Tangents.Length ) v.Tangent = new Vector4( s.Tangents[i].X, s.Tangents[i].Y, s.Tangents[i].Z, s.Tangents[i].W );
		if ( s.UVs.Count > 0 && i < s.UVs[0].Length ) v.TexCoord0 = new Vector4( s.UVs[0][i].X, s.UVs[0][i].Y, 0, 0 );
		if ( s.UVs.Count > 1 && i < s.UVs[1].Length ) v.TexCoord1 = new Vector4( s.UVs[1][i].X, s.UVs[1][i].Y, 0, 0 );
		if ( i < s.Colors.Length ) v.Color = new Color( s.Colors[i].X, s.Colors[i].Y, s.Colors[i].Z, s.Colors[i].W ).ToColor32();
		return v;
	}

	int IMeshGlueStatic.GetModelNumVertices( IIModel model ) => DrawCalls( model ).Sum( s => s.Positions.Length );

	void IMeshGlueStatic.GetModelVertices( IIModel model, IntPtr vertices, uint numVertices )
	{
		if ( vertices == IntPtr.Zero ) return;
		var out_ = (Vertex*)vertices;
		uint n = 0;
		foreach ( var s in DrawCalls( model ) )
			for ( int i = 0; i < s.Positions.Length && n < numVertices; i++ ) out_[n++] = ToVertex( s, i );
	}

	int IMeshGlueStatic.GetModelNumIndices( IIModel model ) => DrawCalls( model ).Sum( s => s.Indices.Length );

	void IMeshGlueStatic.GetModelIndices( IIModel model, IntPtr indices, uint numIndices )
	{
		if ( indices == IntPtr.Zero ) return;
		var out_ = (uint*)indices;
		uint n = 0, baseVertex = 0;
		foreach ( var s in DrawCalls( model ) )
		{
			for ( int i = 0; i < s.Indices.Length && n < numIndices; i++ ) out_[n++] = baseVertex + (uint)s.Indices[i];
			baseVertex += (uint)s.Positions.Length;
		}
	}

	int IMeshGlueStatic.GetDrawCallVertexCount( IIModel model, int mesh, int drawCall ) => Surface( model, mesh, drawCall )?.Positions.Length ?? 0;

	int IMeshGlueStatic.GetDrawCallIndexCount( IIModel model, int mesh, int drawCall ) => Surface( model, mesh, drawCall )?.Indices.Length ?? 0;

	int IMeshGlueStatic.GetDrawCallStreams( IIModel model, int mesh, int drawCall )
	{
		if ( Surface( model, mesh, drawCall ) is not { } s ) return 0;
		int streams = 1;
		if ( s.Normals.Length > 0 ) streams |= 2;
		if ( s.Tangents.Length > 0 ) streams |= 4;
		if ( s.UVs.Count > 0 ) streams |= 8;
		if ( s.UVs.Count > 1 ) streams |= 16;
		if ( s.Colors.Length > 0 ) streams |= 32;
		return streams;
	}

	bool IMeshGlueStatic.ReadDrawCall( IIModel model, int mesh, int drawCall, IntPtr vertices, uint numVertices, IntPtr indices, uint numIndices, out uint usedVertices )
	{
		usedVertices = 0;
		if ( Surface( model, mesh, drawCall ) is not { } s || vertices == IntPtr.Zero || indices == IntPtr.Zero ) return false;
		if ( numVertices < s.Positions.Length || numIndices < s.Indices.Length ) return false;
		var v = (Vertex*)vertices;
		for ( int i = 0; i < s.Positions.Length; i++ ) v[i] = ToVertex( s, i );
		var ix = (uint*)indices;
		for ( int i = 0; i < s.Indices.Length; i++ ) ix[i] = (uint)s.Indices[i];
		usedVertices = (uint)s.Positions.Length;
		return true;
	}

	int IMeshGlueStatic.GetModelIndexCount( IIModel model, int drawCall )
	{
		var calls = DrawCalls( model );
		return drawCall >= 0 && drawCall < calls.Count ? calls[drawCall].Indices.Length : 0;
	}

	int IMeshGlueStatic.GetModelIndexStart( IIModel model, int drawCall )
	{
		var calls = DrawCalls( model );
		return calls.Take( Math.Clamp( drawCall, 0, calls.Count ) ).Sum( s => s.Indices.Length );
	}

	int IMeshGlueStatic.GetModelBaseVertex( IIModel model, int drawCall ) => 0;

	int IMeshGlueStatic.GetModelLodIndexCount( IIModel model, int lod ) => model is ModelResource m
		? m.Data.VisibleMeshes( lod ).Sum( i => m.Data.Meshes[i].Surfaces.Sum( s => s.Geometry.Indices.Length ) )
		: 0;

	int IMeshGlueStatic.TriangulatePolygon( IntPtr pPolygonVerts, int nNumVerts, IntPtr pOutIndexList, int nMaxIndices )
	{
		if ( pPolygonVerts == IntPtr.Zero || pOutIndexList == IntPtr.Zero || nNumVerts < 3 || nMaxIndices < 3 ) return 0;
		var points = new ReadOnlySpan<Vector3>( (void*)pPolygonVerts, nNumVerts );
		var triangles = PolygonTriangulation.Triangulate( points, PolygonTriangulation.PolygonNormal( points ) );
		var count = Math.Min( triangles.Length, nMaxIndices - nMaxIndices % 3 );
		triangles.AsSpan( 0, count ).CopyTo( new Span<int>( (void*)pOutIndexList, count ) );
		return count;
	}

	// The parts of a to b inside the polygon, as point pairs in order from a. Both are taken to lie in the polygon's plane.
	void IMeshGlueStatic.ClipPolygonLineSegment( IntPtr pPolygonVerts, int nNumVerts, Vector3 vA, Vector3 vB, ICUtlVectorVector pOutSegmentPointsInside )
	{
		if ( pPolygonVerts == IntPtr.Zero || nNumVerts < 3 || pOutSegmentPointsInside is not Core.UtlVectorVector inside ) return;
		var points = new ReadOnlySpan<Vector3>( (void*)pPolygonVerts, nNumVerts );
		var normal = PolygonTriangulation.PolygonNormal( points );
		if ( normal.LengthSquared < 1e-12f ) return;

		var x = (points[1] - points[0]).Normal;
		if ( x.LengthSquared < 0.5f ) x = Vector3.Cross( normal, MathF.Abs( normal.z ) < 0.9f ? Vector3.Up : Vector3.Forward ).Normal;
		var y = Vector3.Cross( normal, x ).Normal;
		var origin = points[0];
		Vector2 Flat( Vector3 p ) => new( Vector3.Dot( p - origin, x ), Vector3.Dot( p - origin, y ) );

		var flat = new Vector2[nNumVerts];
		for ( int i = 0; i < nNumVerts; i++ ) flat[i] = Flat( points[i] );
		Vector2 a = Flat( vA ), d = Flat( vB ) - a;
		if ( d.LengthSquared < 1e-12f ) return;

		var cuts = new List<float> { 0, 1 };
		for ( int i = 0; i < nNumVerts; i++ )
		{
			Vector2 p = flat[i], e = flat[(i + 1) % nNumVerts] - p;
			var cross = d.x * e.y - d.y * e.x;
			if ( MathF.Abs( cross ) < 1e-9f ) continue;
			var t = ((p.x - a.x) * e.y - (p.y - a.y) * e.x) / cross;
			var u = ((p.x - a.x) * d.y - (p.y - a.y) * d.x) / cross;
			if ( t > 0 && t < 1 && u >= 0 && u <= 1 ) cuts.Add( t );
		}
		cuts.Sort();

		bool Inside( Vector2 q )
		{
			bool odd = false;
			for ( int i = 0, j = nNumVerts - 1; i < nNumVerts; j = i++ )
			{
				if ( (flat[i].y > q.y) != (flat[j].y > q.y) && q.x < (flat[j].x - flat[i].x) * (q.y - flat[i].y) / (flat[j].y - flat[i].y) + flat[i].x ) odd = !odd;
			}
			return odd;
		}

		float start = -1;
		for ( int i = 0; i + 1 < cuts.Count; i++ )
		{
			var within = cuts[i + 1] - cuts[i] > 1e-6f && Inside( a + d * ((cuts[i] + cuts[i + 1]) / 2) );
			if ( within && start < 0 ) start = cuts[i];
			if ( start >= 0 && (!within || i + 2 == cuts.Count) )
			{
				var end = within ? cuts[i + 1] : cuts[i];
				if ( end > start )
				{
					inside.Items.Add( vA + (vB - vA) * start );
					inside.Items.Add( vA + (vB - vA) * end );
				}
				start = -1;
			}
		}
	}
}

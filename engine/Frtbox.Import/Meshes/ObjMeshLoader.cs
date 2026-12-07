using System.Globalization;
using System.Numerics;
using Frtbox.Assets.Models;

namespace Frtbox.Import.Meshes;

// OBJ has no axis metadata: positions are taken as Y-up.
public sealed class ObjMeshLoader : IMeshSourceLoader<MeshScene>
{
	public bool CanLoad( string extension ) => extension == "obj";

	public MeshScene Load( MeshImportRequest request, CancellationToken cancellationToken = default )
	{
		var path = request.FullPath ?? throw new FileNotFoundException( $"{request.ResourcePath} was not found", request.ResourcePath );
		return Read( File.ReadAllText( path ), cancellationToken );
	}

	sealed class Builder( string name, string material )
	{
		public readonly string Name = name;
		public readonly string Material = material;
		public readonly List<(int V, int T, int N, int Smooth)> Corners = [];
		public readonly List<int> Triangles = [];
		public readonly Dictionary<(int, int, int, int), int> Lookup = [];
	}

	public static MeshScene Read( string text, CancellationToken cancellationToken = default )
	{
		var scene = new MeshScene();
		var positions = new List<Vector3>();
		var uvs = new List<Vector2>();
		var normals = new List<Vector3>();
		var colors = new List<Vector4>();
		var builders = new List<Builder>();
		string group = "default", material = "";
		int smooth = 0;
		Builder? current = null;

		Builder Current()
		{
			if ( current is { } c && c.Name == group && c.Material == material ) return c;
			current = builders.FirstOrDefault( b => b.Name == group && b.Material == material );
			if ( current is null ) builders.Add( current = new Builder( group, material ) );
			return current;
		}

		int lineNumber = 0;
		foreach ( var raw in text.AsSpan().EnumerateLines() )
		{
			lineNumber++;
			if ( ( lineNumber & 0xFFFF ) == 0 ) cancellationToken.ThrowIfCancellationRequested();
			var line = raw.Trim();
			int hash = line.IndexOf( '#' );
			if ( hash >= 0 ) line = line[..hash].TrimEnd();
			if ( line.IsEmpty ) continue;

			var parts = line.ToString().Split( (char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries );
			switch ( parts[0] )
			{
				case "v":
					positions.Add( Coordinates.FromYUp( new Vector3( F( parts, 1 ), F( parts, 2 ), F( parts, 3 ) ) ) );
					// The common extension "v x y z r g b".
					if ( parts.Length >= 7 ) colors.Add( new Vector4( F( parts, 4 ), F( parts, 5 ), F( parts, 6 ), 1 ) );
					break;
				case "vt":
					uvs.Add( new Vector2( F( parts, 1 ), 1 - F( parts, 2 ) ) );
					break;
				case "vn":
					normals.Add( Coordinates.FromYUp( new Vector3( F( parts, 1 ), F( parts, 2 ), F( parts, 3 ) ) ) );
					break;
				case "o" or "g":
					group = parts.Length > 1 ? string.Join( ' ', parts[1..] ) : "default";
					break;
				case "usemtl":
					material = parts.Length > 1 ? string.Join( ' ', parts[1..] ) : "";
					break;
				case "s":
					smooth = parts.Length > 1 && parts[1] != "off" && int.TryParse( parts[1], CultureInfo.InvariantCulture, out var s ) ? s : 0;
					break;
				case "f":
					AddFace( Current(), parts, positions.Count, uvs.Count, normals.Count, smooth, scene, lineNumber );
					break;
			}
		}

		bool hasColors = colors.Count == positions.Count && colors.Count > 0;
		var node = 0;
		scene.Nodes.Add( new MeshNode( "root", -1, Matrix4x4.Identity, Matrix4x4.Identity ) );
		foreach ( var group2 in builders.Where( b => b.Triangles.Count > 0 ).GroupBy( b => b.Name ) )
		{
			scene.Nodes.Add( new MeshNode( group2.Key, 0, Matrix4x4.Identity, Matrix4x4.Identity ) );
			node = scene.Nodes.Count - 1;
			var part = new MeshPart { Name = group2.Key, Node = node };
			foreach ( var b in group2 ) part.Surfaces.Add( Build( b, positions, uvs, normals, hasColors ? colors : null ) );
			scene.Parts.Add( part );
		}
		return scene;
	}

	static void AddFace( Builder b, string[] parts, int vCount, int tCount, int nCount, int smooth, MeshScene scene, int lineNumber )
	{
		var corners = new List<int>( parts.Length - 1 );
		for ( int i = 1; i < parts.Length; i++ )
		{
			var refs = parts[i].Split( '/' );
			int v = Index( refs[0], vCount );
			int t = refs.Length > 1 && refs[1].Length > 0 ? Index( refs[1], tCount ) : -1;
			int n = refs.Length > 2 && refs[2].Length > 0 ? Index( refs[2], nCount ) : -1;
			if ( v < 0 || v >= vCount || t >= tCount || n >= nCount )
			{
				scene.Warnings.Add( $"line {lineNumber}: face refers to a missing vertex; skipped" );
				return;
			}
			// Without a file normal, a flat face keeps its corners apart (smooth -1 never matches across faces).
			int group = n >= 0 ? 0 : smooth != 0 ? smooth : -1 - b.Triangles.Count;
			var key = (v, t, n, group);
			if ( !b.Lookup.TryGetValue( key, out int index ) )
			{
				index = b.Corners.Count;
				b.Corners.Add( (v, t, n, group) );
				b.Lookup[key] = index;
			}
			corners.Add( index );
		}
		for ( int i = 1; i + 1 < corners.Count; i++ ) b.Triangles.AddRange( [corners[0], corners[i], corners[i + 1]] );
	}

	static int Index( string s, int count )
	{
		if ( !int.TryParse( s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i ) ) return -1;
		return i < 0 ? count + i : i - 1;
	}

	static float F( string[] parts, int i ) => i < parts.Length && float.TryParse( parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0;

	static MeshSurface Build( Builder b, List<Vector3> positions, List<Vector2> uvs, List<Vector3> normals, List<Vector4>? colors )
	{
		int n = b.Corners.Count;
		var surface = new MeshSurface
		{
			Material = b.Material,
			Positions = new Vector3[n],
			Normals = new Vector3[n],
			Indices = [.. b.Triangles],
		};
		bool anyUv = b.Corners.Any( c => c.T >= 0 );
		var uv = anyUv ? new Vector2[n] : null;
		if ( colors is not null ) surface.Colors = new Vector4[n];
		for ( int i = 0; i < n; i++ )
		{
			var c = b.Corners[i];
			surface.Positions[i] = positions[c.V];
			if ( c.N >= 0 ) surface.Normals[i] = FbxMeshLoader.SafeNormalize( normals[c.N] );
			if ( uv is not null && c.T >= 0 ) uv[i] = uvs[c.T];
			if ( colors is not null ) surface.Colors[i] = colors[c.V];
		}
		if ( uv is not null ) surface.UVs.Add( uv );

		// Missing normals: area-weighted face normals summed per corner (corners of a flat face are never shared).
		var missing = b.Corners.Select( c => c.N < 0 ).ToArray();
		if ( missing.Any( x => x ) )
		{
			var sums = new Vector3[n];
			// Smooth corners share by position within their group, even across the per-uv split.
			var byPosition = new Dictionary<(int V, int Group), Vector3>();
			for ( int t = 0; t + 2 < surface.Indices.Length; t += 3 )
			{
				int a = surface.Indices[t], c1 = surface.Indices[t + 1], c2 = surface.Indices[t + 2];
				var face = Vector3.Cross( surface.Positions[c1] - surface.Positions[a], surface.Positions[c2] - surface.Positions[a] );
				foreach ( var i in (ReadOnlySpan<int>)[a, c1, c2] )
				{
					if ( !missing[i] ) continue;
					if ( b.Corners[i].Smooth > 0 )
					{
						var key = (b.Corners[i].V, b.Corners[i].Smooth);
						byPosition[key] = byPosition.GetValueOrDefault( key ) + face;
					}
					else sums[i] += face;
				}
			}
			for ( int i = 0; i < n; i++ )
			{
				if ( !missing[i] ) continue;
				var s = b.Corners[i].Smooth > 0 ? byPosition[(b.Corners[i].V, b.Corners[i].Smooth)] : sums[i];
				surface.Normals[i] = FbxMeshLoader.SafeNormalize( s );
			}
		}
		return surface;
	}
}

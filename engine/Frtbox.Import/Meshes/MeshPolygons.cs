using System.Globalization;
using System.Numerics;
using Frtbox.Import.Native;

namespace Frtbox.Import.Meshes;

// A mesh file's faces as the file has them, quads and n-gons whole, which an editable mesh is made from. Axes, units and texture coordinates are those the triangle loaders give for the same file.
public sealed class MeshPolygons
{
	public List<Vector3> Positions { get; } = [];
	public List<int> FaceSizes { get; } = [];

	// Per face, into Materials.
	public List<int> FaceMaterials { get; } = [];

	// Per corner in face order, as are the three streams after it; a stream the file lacks holds defaults.
	public List<int> Indices { get; } = [];
	public List<Vector2> TexCoords { get; } = [];
	public List<Vector3> Normals { get; } = [];
	public List<Vector4> Colors { get; } = [];

	public bool HasTexCoords { get; private set; }
	public bool HasNormals { get; private set; }
	public bool HasColors { get; private set; }

	public List<string> Materials { get; } = [];

	public static MeshPolygons Read( string path ) => Path.GetExtension( path ).ToLowerInvariant() switch
	{
		".fbx" => ReadFbx( Path.GetFileName( path ), File.ReadAllBytes( path ) ),
		".obj" => ReadObj( File.ReadAllText( path ) ),
		var extension => throw new NotSupportedException( $"{extension} files have no polygon reader" ),
	};

	int Material( string name )
	{
		int index = Materials.IndexOf( name );
		if ( index >= 0 ) return index;
		Materials.Add( name );
		return Materials.Count - 1;
	}

	public static MeshPolygons ReadObj( string text )
	{
		var mesh = new MeshPolygons();
		var positions = new List<Vector3>();
		var uvs = new List<Vector2>();
		var normals = new List<Vector3>();
		var colors = new List<Vector4>();
		var fileVertices = new List<int>();
		var corners = new List<(int V, int T, int N)>();
		string material = "";
		bool everyNormal = true;

		foreach ( var raw in text.AsSpan().EnumerateLines() )
		{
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
				case "usemtl":
					material = parts.Length > 1 ? string.Join( ' ', parts[1..] ) : "";
					break;
				case "f":
					corners.Clear();
					for ( int i = 1; i < parts.Length; i++ )
					{
						var refs = parts[i].Split( '/' );
						int v = Index( refs[0], positions.Count );
						int t = refs.Length > 1 && refs[1].Length > 0 ? Index( refs[1], uvs.Count ) : -1;
						int n = refs.Length > 2 && refs[2].Length > 0 ? Index( refs[2], normals.Count ) : -1;
						if ( v < 0 || v >= positions.Count || t >= uvs.Count || n >= normals.Count )
						{
							corners.Clear();
							break;
						}
						corners.Add( (v, t, n) );
					}
					if ( corners.Count < 3 ) break;

					mesh.FaceSizes.Add( corners.Count );
					mesh.FaceMaterials.Add( mesh.Material( material ) );
					foreach ( var (v, t, n) in corners )
					{
						fileVertices.Add( v );
						mesh.TexCoords.Add( t >= 0 ? uvs[t] : default );
						mesh.Normals.Add( n >= 0 ? FbxMeshLoader.SafeNormalize( normals[n] ) : default );
						mesh.HasTexCoords |= t >= 0;
						everyNormal &= n >= 0;
					}
					break;
			}
		}

		// Only the vertices a face uses, in the file's order.
		var used = new int[positions.Count];
		foreach ( int v in fileVertices ) used[v] = 1;
		for ( int i = 0; i < used.Length; i++ )
		{
			if ( used[i] == 0 ) { used[i] = -1; continue; }
			used[i] = mesh.Positions.Count;
			mesh.Positions.Add( positions[i] );
		}

		mesh.HasNormals = everyNormal && fileVertices.Count > 0;
		mesh.HasColors = colors.Count == positions.Count && fileVertices.Count > 0;
		foreach ( int v in fileVertices )
		{
			mesh.Indices.Add( used[v] );
			mesh.Colors.Add( mesh.HasColors ? colors[v] : Vector4.One );
		}
		return mesh;
	}

	static int Index( string s, int count )
	{
		if ( !int.TryParse( s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i ) ) return -1;
		return i < 0 ? count + i : i - 1;
	}

	static float F( string[] parts, int i ) => i < parts.Length && float.TryParse( parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0;

	// Every node's mesh, in the scene's space.
	public static unsafe MeshPolygons ReadFbx( string name, byte[] file )
	{
		AssetLib.EnsureLoaded();
		nint fbx;
		var error = new byte[512];
		fixed ( byte* data = file )
		fixed ( byte* e = error )
			fbx = AssetLib.frt_fbx_load( data, (nuint)file.Length, e, (nuint)error.Length );
		if ( fbx == 0 ) throw new InvalidDataException( $"{name}: {System.Text.Encoding.UTF8.GetString( error ).TrimEnd( '\0' )}" );

		var mesh = new MeshPolygons();
		try
		{
			bool everyNormal = true;
			var info = stackalloc int[7];
			var m = stackalloc float[12];
			int nodes = AssetLib.frt_fbx_node_count( fbx );
			for ( int node = 0; node < nodes; node++ )
			{
				AssetLib.frt_fbx_node_polygons_info( fbx, node, info );
				int faceCount = info[1], cornerCount = info[2];
				if ( faceCount == 0 ) continue;
				bool hasUvs = info[3] != 0, hasNormals = info[4] != 0, hasColors = info[5] != 0;

				var positions = new Vector3[info[0]];
				var faceSizes = new int[faceCount];
				var faceMaterials = new int[faceCount];
				var indices = new int[cornerCount];
				var uvs = new Vector2[cornerCount];
				var normals = new Vector3[cornerCount];
				var colors = new Vector4[cornerCount];
				fixed ( Vector3* p = positions, n = normals )
				fixed ( int* sizes = faceSizes, materials = faceMaterials, ix = indices )
				fixed ( Vector2* uv = uvs )
				fixed ( Vector4* c = colors )
					AssetLib.frt_fbx_node_polygons( fbx, node, (float*)p, sizes, materials, ix, (float*)uv, (float*)n, (float*)c );

				AssetLib.frt_fbx_node_world( fbx, node, m );
				var world = FbxMeshLoader.ToSbox( m );
				var normalMatrix = FbxMeshLoader.NormalMatrix( world );
				// A mirroring world turns each face over
				bool mirrored = world.GetDeterminant() < 0;

				int firstVertex = mesh.Positions.Count;
				foreach ( var p in positions ) mesh.Positions.Add( Vector3.Transform( Coordinates.FromYUp( p ), world ) );

				var materialOf = new int[info[6]];
				Array.Fill( materialOf, -1 );
				int at = 0;
				for ( int face = 0; face < faceCount; face++ )
				{
					int size = faceSizes[face], slot = faceMaterials[face];
					if ( materialOf[slot] < 0 ) materialOf[slot] = mesh.Material( AssetLib.Utf8( AssetLib.frt_fbx_node_polygon_material( fbx, node, slot ) ) );
					mesh.FaceSizes.Add( size );
					mesh.FaceMaterials.Add( materialOf[slot] );
					for ( int j = 0; j < size; j++ )
					{
						int corner = at + (mirrored ? size - 1 - j : j);
						mesh.Indices.Add( firstVertex + indices[corner] );
						mesh.TexCoords.Add( uvs[corner] );
						mesh.Normals.Add( hasNormals ? FbxMeshLoader.SafeNormalize( Vector3.TransformNormal( Coordinates.FromYUp( normals[corner] ), normalMatrix ) ) : default );
						mesh.Colors.Add( hasColors ? colors[corner] : Vector4.One );
					}
					at += size;
				}

				mesh.HasTexCoords |= hasUvs;
				mesh.HasColors |= hasColors;
				everyNormal &= hasNormals;
			}
			mesh.HasNormals = everyNormal && mesh.FaceSizes.Count > 0;
		}
		finally
		{
			AssetLib.frt_fbx_free( fbx );
		}
		return mesh;
	}
}

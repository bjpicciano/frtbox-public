using System.Numerics;
using System.Runtime.InteropServices;
using Frtbox.Assets.Models;
using Frtbox.Import.Native;

namespace Frtbox.Import.Meshes;

// Triangulated, missing normals and tangents generated, split by material, the file's own units kept: as s&box imports FBX.
public sealed class FbxMeshLoader : IMeshSourceLoader<MeshScene>
{
	public bool CanLoad( string extension ) => extension == "fbx";

	public MeshScene Load( MeshImportRequest request, CancellationToken cancellationToken = default )
	{
		var path = request.FullPath ?? throw new FileNotFoundException( $"{request.ResourcePath} was not found", request.ResourcePath );
		return ReadFile( path );
	}

	public static MeshScene ReadFile( string path ) => Read( path, File.ReadAllBytes( path ) );

	public static unsafe MeshScene Read( string path, byte[] file, CancellationToken cancellationToken = default )
	{
		cancellationToken.ThrowIfCancellationRequested();
		AssetLib.EnsureLoaded();
		var scene = new MeshScene { FileUnitMetres = FbxGlobalSettings.UnitScaleFactor( file ) / 100 };

		nint fbx;
		var error = new byte[512];
		fixed ( byte* data = file )
		fixed ( byte* e = error )
			fbx = AssetLib.frt_fbx_load( data, (nuint)file.Length, e, (nuint)error.Length );
		if ( fbx == 0 ) throw new InvalidDataException( $"{Path.GetFileName( path )}: {System.Text.Encoding.UTF8.GetString( error ).TrimEnd( '\0' )}" );

		try
		{
			int nodeCount = AssetLib.frt_fbx_node_count( fbx );
			var worlds = new Matrix4x4[nodeCount];
			var m = stackalloc float[12];
			for ( int i = 0; i < nodeCount; i++ )
			{
				int parent = AssetLib.frt_fbx_node_parent( fbx, i );
				AssetLib.frt_fbx_node_local( fbx, i, m );
				var local = ToSbox( m );
				AssetLib.frt_fbx_node_world( fbx, i, m );
				worlds[i] = ToSbox( m );
				var name = AssetLib.Utf8( AssetLib.frt_fbx_node_name( fbx, i ) );
				scene.Nodes.Add( new MeshNode( name.Length > 0 ? name : $"node{i}", parent, local, worlds[i] ) );
			}
			cancellationToken.ThrowIfCancellationRequested();

			var boneOfNode = ReadBones( fbx, scene );

			int surfaceCount = AssetLib.frt_fbx_surface_count( fbx );
			var parts = new Dictionary<int, MeshPart>();
			for ( int s = 0; s < surfaceCount; s++ )
			{
				cancellationToken.ThrowIfCancellationRequested();
				var surface = ReadSurface( fbx, s, worlds, boneOfNode, scene.Warnings, out int node );
				if ( surface.Indices.Length == 0 ) continue;
				if ( !parts.TryGetValue( node, out var part ) )
				{
					parts[node] = part = new MeshPart { Name = scene.Nodes[node].Name, Node = node };
					scene.Parts.Add( part );
				}
				TangentGenerator.Generate( surface );
				part.Surfaces.Add( surface );
			}

			scene.DeclaredTakes = AssetLib.frt_fbx_take_count( fbx );
			scene.Takes.AddRange( ReadTakes( fbx, scene, FbxGlobalSettings.FrameRate( file ), cancellationToken ) );
		}
		finally
		{
			AssetLib.frt_fbx_free( fbx );
		}
		return scene;
	}

	// Nodes between two bones are bones too, so a skeleton has no gaps.
	static Dictionary<int, int> ReadBones( nint fbx, MeshScene scene )
	{
		int count = scene.Nodes.Count;
		var isBone = new bool[count];
		for ( int i = 0; i < count; i++ ) isBone[i] = AssetLib.frt_fbx_node_is_skin_bone( fbx, i ) != 0 || AssetLib.frt_fbx_node_is_bone( fbx, i ) != 0;
		for ( int i = 0; i < count; i++ )
		{
			if ( !isBone[i] ) continue;
			var between = new List<int>();
			int p = scene.Nodes[i].Parent;
			while ( p >= 0 && !isBone[p] )
			{
				between.Add( p );
				p = scene.Nodes[p].Parent;
			}
			if ( p >= 0 ) foreach ( var b in between ) isBone[b] = true;
		}

		var boneOfNode = new Dictionary<int, int>();
		for ( int i = 0; i < count; i++ )
		{
			if ( !isBone[i] ) continue;
			int parent = scene.Nodes[i].Parent;
			while ( parent >= 0 && !isBone[parent] ) parent = scene.Nodes[parent].Parent;
			boneOfNode[i] = scene.Bones.Count;
			scene.Bones.Add( new MeshBone( scene.Nodes[i].Name, parent >= 0 && boneOfNode.TryGetValue( parent, out var b ) ? b : -1, scene.Nodes[i].World ) );
		}
		return boneOfNode;
	}

	static unsafe MeshSurface ReadSurface( nint fbx, int s, Matrix4x4[] worlds, Dictionary<int, int> boneOfNode, List<string> warnings, out int node )
	{
		var info = stackalloc int[8];
		AssetLib.frt_fbx_surface_info( fbx, s, info );
		node = info[0];
		int uvSets = info[1], count = info[6], indexCount = info[7], per = info[5];
		bool hasNormals = info[2] != 0, hasTangents = info[3] != 0, hasColors = info[4] != 0;
		var world = worlds[node];
		var normalMatrix = NormalMatrix( world );
		float mirror = world.GetDeterminant() < 0 ? -1 : 1;

		var surface = new MeshSurface { Material = AssetLib.Utf8( AssetLib.frt_fbx_surface_material( fbx, s ) ) };

		var v3 = new Vector3[count];
		fixed ( Vector3* p = v3 ) AssetLib.frt_fbx_surface_positions( fbx, s, (float*)p );
		surface.Positions = new Vector3[count];
		for ( int i = 0; i < count; i++ ) surface.Positions[i] = Vector3.Transform( FromYUp( v3[i] ), world );

		if ( hasNormals )
		{
			fixed ( Vector3* p = v3 ) AssetLib.frt_fbx_surface_normals( fbx, s, (float*)p );
			surface.Normals = new Vector3[count];
			for ( int i = 0; i < count; i++ ) surface.Normals[i] = SafeNormalize( Vector3.TransformNormal( FromYUp( v3[i] ), normalMatrix ) );
		}

		if ( hasTangents )
		{
			var t = new Vector4[count];
			fixed ( Vector4* p = t ) AssetLib.frt_fbx_surface_tangents( fbx, s, (float*)p );
			surface.Tangents = new Vector4[count];
			for ( int i = 0; i < count; i++ )
				surface.Tangents[i] = new Vector4( SafeNormalize( Vector3.TransformNormal( FromYUp( new Vector3( t[i].X, t[i].Y, t[i].Z ) ), world ) ), t[i].W * mirror );
		}

		for ( int set = 0; set < uvSets; set++ )
		{
			var uv = new Vector2[count];
			fixed ( Vector2* p = uv ) AssetLib.frt_fbx_surface_uvs( fbx, s, set, (float*)p );
			surface.UVs.Add( uv );
		}

		if ( hasColors )
		{
			surface.Colors = new Vector4[count];
			fixed ( Vector4* p = surface.Colors ) AssetLib.frt_fbx_surface_colors( fbx, s, (float*)p );
		}

		if ( per > 0 && count > 0 )
		{
			var bones = new int[count * per];
			var weights = new float[count * per];
			fixed ( int* b = bones )
			fixed ( float* w = weights )
				AssetLib.frt_fbx_surface_skin( fbx, s, b, w );
			for ( int i = 0; i < bones.Length; i++ ) bones[i] = bones[i] >= 0 && boneOfNode.TryGetValue( bones[i], out var bone ) ? bone : 0;
			surface.BonesPerVertex = per;
			surface.BoneIndices = bones;
			surface.BoneWeights = weights;
		}

		var indices = new int[indexCount];
		fixed ( int* p = indices ) AssetLib.frt_fbx_surface_indices( fbx, s, p );
		// ufbx's triangles are counter-clockwise, as ours; the axis change is a rotation; a mirroring world flips them
		surface.Indices = mirror > 0 ? indices : Coordinates.ReverseWinding( indices );

		ReadMorphs( fbx, s, surface, world, normalMatrix, warnings );
		return surface;
	}

	static unsafe void ReadMorphs( nint fbx, int s, MeshSurface surface, Matrix4x4 world, Matrix4x4 normalMatrix, List<string> warnings )
	{
		int count = AssetLib.frt_fbx_surface_morph_count( fbx, s );
		if ( count == 0 ) return;

		// The surface's normals as the file has them, before the world transform: a morphed normal is the file's plus its offset
		var fileNormals = new Vector3[surface.VertexCount];
		fixed ( Vector3* p = fileNormals ) AssetLib.frt_fbx_surface_normals( fbx, s, (float*)p );

		bool haveNormals = surface.Normals.Length == surface.VertexCount;
		var info = stackalloc int[3];
		for ( int m = 0; m < count; m++ )
		{
			AssetLib.frt_fbx_surface_morph_info( fbx, s, m, info );
			int moved = info[0];
			var name = AssetLib.Utf8( AssetLib.frt_fbx_surface_morph_name( fbx, s, m ) );
			if ( info[1] > 1 ) warnings.Add( $"blend shape {name}: {info[1] - 1} in-between shapes not read; its final shape is used at every weight" );
			if ( name.Length == 0 || moved <= 0 ) continue;

			var morph = new MeshMorph { Name = name, DefaultWeight = (float)AssetLib.frt_fbx_surface_morph_weight( fbx, s, m ), Vertices = new int[moved], Positions = new Vector3[moved], Normals = new Vector3[moved] };
			var normals = new Vector3[moved];
			fixed ( int* v = morph.Vertices )
			fixed ( Vector3* pp = morph.Positions )
			fixed ( Vector3* np = normals )
				AssetLib.frt_fbx_surface_morph_deltas( fbx, s, m, v, (float*)pp, (float*)np );

			for ( int k = 0; k < moved; k++ )
			{
				// An offset is a direction: the world's linear part moves it
				morph.Positions[k] = Vector3.TransformNormal( FromYUp( morph.Positions[k] ), world );
				if ( info[2] == 0 || !haveNormals ) continue;
				int vertex = morph.Vertices[k];
				var normal = SafeNormalize( Vector3.TransformNormal( FromYUp( fileNormals[vertex] + normals[k] ), normalMatrix ) );
				morph.Normals[k] = normal - surface.Normals[vertex];
			}

			surface.Morphs.Add( info[2] != 0 && haveNormals ? morph : MorphNormals.Derive( surface, morph ) );
		}
	}

	static unsafe List<AnimationTake> ReadTakes( nint fbx, MeshScene scene, float frameRate, CancellationToken cancellationToken )
	{
		var takes = new List<AnimationTake>();
		int count = AssetLib.frt_fbx_take_count( fbx );
		if ( count == 0 || scene.Bones.Count == 0 ) return takes;
		if ( frameRate <= 0 ) frameRate = 30;
		var nodeOfBone = scene.Bones.Select( b => scene.Nodes.FindIndex( n => n.Name == b.Name ) ).ToArray();
		var x = stackalloc float[10];
		for ( int t = 0; t < count; t++ )
		{
			cancellationToken.ThrowIfCancellationRequested();
			AssetLib.frt_fbx_take_range( fbx, t, out var begin, out var end );
			int frames = Math.Max( 1, (int)Math.Round( Math.Max( 0, end - begin ) * frameRate ) + 1 );
			var take = new AnimationTake { Name = AssetLib.Utf8( AssetLib.frt_fbx_take_name( fbx, t ) ), FrameRate = frameRate, FrameCount = frames };
			for ( int b = 0; b < scene.Bones.Count; b++ )
			{
				int node = nodeOfBone[b];
				if ( node < 0 || AssetLib.frt_fbx_take_animates( fbx, t, node ) == 0 ) continue;
				var track = new BoneTrack { Bone = scene.Bones[b].Name, Positions = new Vector3[frames], Rotations = new Quaternion[frames], Scales = new Vector3[frames] };

				// Relative to the parent node, as the file keeps them: a root bone's parent is an exporter's armature node holding the file's axis and unit conversion, which MeshAssembler.Take applies.
				for ( int f = 0; f < frames; f++ )
				{
					AssetLib.frt_fbx_sample( fbx, t, node, begin + f / (double)frameRate, x );
					track.Positions[f] = FromYUp( new Vector3( x[0], x[1], x[2] ) );
					// Changing axes by the rotation (x, y, z) -> (z, x, y) moves the quaternion's vector part the same way
					track.Rotations[f] = Quaternion.Normalize( new Quaternion( x[5], x[3], x[4], x[6] ) );
					track.Scales[f] = FromYUp( new Vector3( x[7], x[8], x[9] ) );
				}
				take.Tracks.Add( track );
			}
			takes.Add( take );
		}
		return takes;
	}

	internal static unsafe Matrix4x4 ToSbox( float* m )
	{
		// s&box X, Y, Z are the Y-up frame's Z, X, Y; each row is the image of that axis
		var x = FromYUp( new Vector3( m[6], m[7], m[8] ) );
		var y = FromYUp( new Vector3( m[0], m[1], m[2] ) );
		var z = FromYUp( new Vector3( m[3], m[4], m[5] ) );
		var o = FromYUp( new Vector3( m[9], m[10], m[11] ) );
		return new Matrix4x4( x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, o.X, o.Y, o.Z, 1 );
	}

	static Vector3 FromYUp( Vector3 v ) => Coordinates.FromYUp( v );

	internal static Matrix4x4 NormalMatrix( Matrix4x4 m )
	{
		m.Translation = Vector3.Zero;
		return Matrix4x4.Invert( m, out var inverse ) ? Matrix4x4.Transpose( inverse ) : m;
	}

	internal static Vector3 SafeNormalize( Vector3 v )
	{
		float l = v.Length();
		return l > 1e-20f ? v / l : Vector3.UnitZ;
	}
}

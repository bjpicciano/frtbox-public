using System.Numerics;
using System.Runtime.InteropServices;
using Frtbox.Import.Meshes;
using Frtbox.Import.Textures;

namespace Frtbox.Import.Cache;

// Changing a layout means bumping ImportCache.ImporterVersion.
public static class CacheFormats
{
	public static void Write( BinaryWriter w, MeshScene scene )
	{
		w.Write( scene.FileUnitMetres );
		w.Write( scene.Nodes.Count );
		foreach ( var n in scene.Nodes )
		{
			w.Write( n.Name );
			w.Write( n.Parent );
			Write( w, n.Local );
			Write( w, n.World );
		}
		w.Write( scene.Bones.Count );
		foreach ( var b in scene.Bones )
		{
			w.Write( b.Name );
			w.Write( b.Parent );
			Write( w, b.BindPose );
		}
		w.Write( scene.Parts.Count );
		foreach ( var p in scene.Parts )
		{
			w.Write( p.Name );
			w.Write( p.Node );
			w.Write( p.Surfaces.Count );
			foreach ( var s in p.Surfaces ) Write( w, s );
		}
		w.Write( scene.Takes.Count );
		foreach ( var t in scene.Takes )
		{
			w.Write( t.Name );
			w.Write( t.FrameRate );
			w.Write( t.FrameCount );
			w.Write( t.Tracks.Count );
			foreach ( var track in t.Tracks )
			{
				w.Write( track.Bone );
				Span( w, track.Positions );
				Span( w, track.Rotations );
				Span( w, track.Scales );
			}
		}
		w.Write( scene.Warnings.Count );
		foreach ( var x in scene.Warnings ) w.Write( x );
	}

	public static MeshScene ReadScene( BinaryReader r )
	{
		var scene = new MeshScene { FileUnitMetres = r.ReadDouble() };
		for ( int i = r.ReadInt32(); i > 0; i-- ) scene.Nodes.Add( new MeshNode( r.ReadString(), r.ReadInt32(), ReadMatrix( r ), ReadMatrix( r ) ) );
		for ( int i = r.ReadInt32(); i > 0; i-- ) scene.Bones.Add( new MeshBone( r.ReadString(), r.ReadInt32(), ReadMatrix( r ) ) );
		for ( int i = r.ReadInt32(); i > 0; i-- )
		{
			var p = new MeshPart { Name = r.ReadString(), Node = r.ReadInt32() };
			for ( int j = r.ReadInt32(); j > 0; j-- ) p.Surfaces.Add( ReadSurface( r ) );
			scene.Parts.Add( p );
		}
		for ( int i = r.ReadInt32(); i > 0; i-- )
		{
			var take = new AnimationTake { Name = r.ReadString(), FrameRate = r.ReadSingle(), FrameCount = r.ReadInt32() };
			for ( int j = r.ReadInt32(); j > 0; j-- )
				take.Tracks.Add( new BoneTrack { Bone = r.ReadString(), Positions = Array<Vector3>( r ), Rotations = Array<Quaternion>( r ), Scales = Array<Vector3>( r ) } );
			scene.Takes.Add( take );
		}
		for ( int i = r.ReadInt32(); i > 0; i-- ) scene.Warnings.Add( r.ReadString() );
		return scene;
	}

	public static void Write( BinaryWriter w, List<(MeshSurface Surface, string Material)>[] primitives )
	{
		w.Write( primitives.Length );
		foreach ( var list in primitives )
		{
			w.Write( list.Count );
			foreach ( var (surface, material) in list )
			{
				w.Write( material );
				Write( w, surface );
			}
		}
	}

	public static List<(MeshSurface Surface, string Material)>[] ReadPrimitives( BinaryReader r )
	{
		var result = new List<(MeshSurface, string)>[r.ReadInt32()];
		for ( int i = 0; i < result.Length; i++ )
		{
			result[i] = [];
			for ( int j = r.ReadInt32(); j > 0; j-- )
			{
				var material = r.ReadString();
				result[i].Add( (ReadSurface( r ), material) );
			}
		}
		return result;
	}

	static void Write( BinaryWriter w, MeshSurface s )
	{
		w.Write( s.Material );
		Span( w, s.Positions );
		Span( w, s.Normals );
		Span( w, s.Tangents );
		w.Write( s.UVs.Count );
		foreach ( var uv in s.UVs ) Span( w, uv );
		Span( w, s.Colors );
		w.Write( s.BonesPerVertex );
		Span( w, s.BoneIndices );
		Span( w, s.BoneWeights );
		Span( w, s.Indices );
		w.Write( s.Morphs.Count );
		foreach ( var m in s.Morphs )
		{
			w.Write( m.Name );
			w.Write( m.DefaultWeight );
			Span( w, m.Vertices );
			Span( w, m.Positions );
			Span( w, m.Normals );
		}
	}

	static MeshSurface ReadSurface( BinaryReader r )
	{
		var s = new MeshSurface { Material = r.ReadString(), Positions = Array<Vector3>( r ), Normals = Array<Vector3>( r ), Tangents = Array<Vector4>( r ) };
		for ( int i = r.ReadInt32(); i > 0; i-- ) s.UVs.Add( Array<Vector2>( r ) );
		s.Colors = Array<Vector4>( r );
		s.BonesPerVertex = r.ReadInt32();
		s.BoneIndices = Array<int>( r );
		s.BoneWeights = Array<float>( r );
		s.Indices = Array<int>( r );
		int n = s.Positions.Length;
		for ( int i = r.ReadInt32(); i > 0; i-- )
		{
			var m = new MeshMorph { Name = r.ReadString(), DefaultWeight = r.ReadSingle(), Vertices = Array<int>( r ), Positions = Array<Vector3>( r ), Normals = Array<Vector3>( r ) };
			if ( m.Positions.Length != m.Vertices.Length || m.Normals.Length != m.Vertices.Length || m.Vertices.Any( v => (uint)v >= (uint)n ) )
				throw new InvalidDataException( "inconsistent morph arrays" );
			s.Morphs.Add( m );
		}
		if ( s.Normals.Length != n || ( s.Tangents.Length != 0 && s.Tangents.Length != n ) || s.Indices.Any( i => (uint)i >= (uint)n ) )
			throw new InvalidDataException( "inconsistent surface arrays" );
		return s;
	}

	public static void Write( BinaryWriter w, TextureData t )
	{
		w.Write( t.Width );
		w.Write( t.Height );
		w.Write( (int)t.Format );
		w.Write( t.HasMipmaps );
		w.Write( t.IsCube );
		w.Write( (int)t.Kind );
		w.Write( t.HasAlpha );
		w.Write( t.Layers.Count );
		foreach ( var l in t.Layers ) Span<byte>( w, l );
		w.Write( t.Warnings.Count );
		foreach ( var x in t.Warnings ) w.Write( x );
	}

	public static TextureData ReadTexture( BinaryReader r )
	{
		int width = r.ReadInt32(), height = r.ReadInt32();
		var format = (TextureFormat)r.ReadInt32();
		bool mips = r.ReadBoolean(), cube = r.ReadBoolean();
		var kind = (TextureKind)r.ReadInt32();
		bool alpha = r.ReadBoolean();
		var layers = new List<byte[]>();
		for ( int i = r.ReadInt32(); i > 0; i-- ) layers.Add( Array<byte>( r ) );
		var warnings = new List<string>();
		for ( int i = r.ReadInt32(); i > 0; i-- ) warnings.Add( r.ReadString() );
		return new TextureData { Width = width, Height = height, Format = format, HasMipmaps = mips, IsCube = cube, Kind = kind, HasAlpha = alpha, Layers = layers, Warnings = warnings };
	}

	static void Write( BinaryWriter w, Matrix4x4 m ) => w.Write( MemoryMarshal.AsBytes( new ReadOnlySpan<Matrix4x4>( in m ) ) );

	static Matrix4x4 ReadMatrix( BinaryReader r )
	{
		Matrix4x4 m = default;
		r.BaseStream.ReadExactly( MemoryMarshal.AsBytes( new Span<Matrix4x4>( ref m ) ) );
		return m;
	}

	static void Span<T>( BinaryWriter w, ReadOnlySpan<T> values ) where T : unmanaged
	{
		w.Write( values.Length );
		w.Write( MemoryMarshal.AsBytes( values ) );
	}

	static T[] Array<T>( BinaryReader r ) where T : unmanaged
	{
		int n = r.ReadInt32();
		if ( n < 0 || (long)n * Marshal.SizeOf<T>() > r.BaseStream.Length - r.BaseStream.Position ) throw new InvalidDataException( "array length out of range" );
		var a = new T[n];
		r.BaseStream.ReadExactly( MemoryMarshal.AsBytes( a.AsSpan() ) );
		return a;
	}
}

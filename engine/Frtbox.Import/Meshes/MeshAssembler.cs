using System.Numerics;
using Frtbox.Assets.Models;

namespace Frtbox.Import.Meshes;

// Rotation and a uniform scale commute, so only translating last, in model units, changes results. Unverified against s&box: no readable content has a translation with a scale or rotation.
public static class MeshAssembler
{
	public static Matrix4x4 Transform( MeshImportOptions o )
	{
		var m = Matrix4x4.CreateFromQuaternion( Coordinates.FromAngles( o.Rotation ) ) * Matrix4x4.CreateScale( o.Scale ) * Matrix4x4.CreateTranslation( o.Translation );
		var mirror = Matrix4x4.CreateScale( o.MirrorX ? -1 : 1, o.MirrorY ? -1 : 1, o.MirrorZ ? -1 : 1 );
		return m * mirror;
	}

	public const float MaxScale = 1e6f;

	public const float MaxTranslation = 1e9f;

	// Otherwise NaN would reach every vertex, bone and bound.
	public static MeshImportOptions Sanitize( MeshImportOptions o, List<string> warnings )
	{
		static bool Finite( Vector3 v ) => float.IsFinite( v.X ) && float.IsFinite( v.Y ) && float.IsFinite( v.Z );
		if ( !float.IsFinite( o.Scale ) || o.Scale == 0 || MathF.Abs( o.Scale ) > MaxScale )
		{
			warnings.Add( $"import_scale {o.Scale} can't be applied; using 1" );
			o = o with { Scale = 1 };
		}
		if ( !Finite( o.Translation ) || MathF.Abs( o.Translation.X ) > MaxTranslation || MathF.Abs( o.Translation.Y ) > MaxTranslation || MathF.Abs( o.Translation.Z ) > MaxTranslation )
		{
			warnings.Add( $"import_translation {o.Translation} can't be applied; using none" );
			o = o with { Translation = Vector3.Zero };
		}
		if ( !Finite( o.Rotation ) )
		{
			warnings.Add( $"import_rotation {o.Rotation} can't be applied; using none" );
			o = o with { Rotation = Vector3.Zero };
		}
		return o;
	}

	public static bool Includes( MeshScene scene, MeshPart part, MeshImportFilter filter )
	{
		if ( filter.Exceptions.Count == 0 ) return !filter.ExcludeByDefault;
		bool listed = false;
		for ( int n = part.Node; n >= 0 && n < scene.Nodes.Count; n = scene.Nodes[n].Parent )
			if ( filter.Exceptions.Any( x => string.Equals( x, scene.Nodes[n].Name, StringComparison.OrdinalIgnoreCase ) ) ) { listed = true; break; }
		if ( !listed && part.Node < 0 ) listed = filter.Exceptions.Any( x => string.Equals( x, part.Name, StringComparison.OrdinalIgnoreCase ) );
		return filter.ExcludeByDefault ? listed : !listed;
	}

	public static MeshScene Apply( MeshScene source, MeshImportOptions options )
	{
		var m = Transform( options );
		var result = new MeshScene { FileUnitMetres = source.FileUnitMetres, Warnings = [.. source.Warnings] };
		result.Nodes.AddRange( source.Nodes.Select( n => n with { World = n.World * m } ) );
		foreach ( var part in source.Parts.Where( p => Includes( source, p, options.Filter ) ) )
			result.Parts.Add( new MeshPart { Name = part.Name, Node = part.Node, Surfaces = [.. part.Surfaces.Select( s => TransformSurface( s, m ) )] } );
		result.Bones.AddRange( source.Bones.Select( b => b with { BindPose = b.BindPose * m } ) );
		// Local transforms are parent-relative: they take the scale and mirroring, not the model-level rotation and
		// translation (which reach every node through its root's world transform).
		var mirror = new Vector3( options.MirrorX ? -1 : 1, options.MirrorY ? -1 : 1, options.MirrorZ ? -1 : 1 );
		for ( int i = 0; i < result.Nodes.Count; i++ ) result.Nodes[i] = result.Nodes[i] with { Local = ScaleLocal( result.Nodes[i].Local, options.Scale, mirror ) };

		var offset = AlignmentOffset( result, options );
		// What a root's track is moved by: the same transform its bind pose gets, alignment shift included.
		var placed = m * Matrix4x4.CreateTranslation( offset );
		if ( offset != Vector3.Zero )
		{
			foreach ( var s in result.Surfaces )
				for ( int i = 0; i < s.Positions.Length; i++ ) s.Positions[i] += offset;
			var shift = Matrix4x4.CreateTranslation( offset );
			for ( int i = 0; i < result.Nodes.Count; i++ ) result.Nodes[i] = result.Nodes[i] with { World = result.Nodes[i].World * shift };
			for ( int i = 0; i < result.Bones.Count; i++ ) result.Bones[i] = result.Bones[i] with { BindPose = result.Bones[i].BindPose * shift };
		}
		result.Takes.AddRange( source.Takes.Select( t => Take( t, source, result, placed, mirror ) ) );
		return result;
	}

	static Vector3 AlignmentOffset( MeshScene scene, MeshImportOptions o )
	{
		if ( o.AlignX == MeshOriginAlignment.None && o.AlignY == MeshOriginAlignment.None && o.AlignZ == MeshOriginAlignment.None ) return Vector3.Zero;
		if ( scene.Bounds() is not { } b ) return Vector3.Zero;
		static float Axis( MeshOriginAlignment a, float min, float max ) => a switch
		{
			MeshOriginAlignment.BoundsCenter => -( min + max ) / 2,
			MeshOriginAlignment.BoundsMin => -min,
			MeshOriginAlignment.BoundsMax => -max,
			_ => 0,
		};
		return new Vector3( Axis( o.AlignX, b.Min.X, b.Max.X ), Axis( o.AlignY, b.Min.Y, b.Max.Y ), Axis( o.AlignZ, b.Min.Z, b.Max.Z ) );
	}

	static Matrix4x4 ScaleLocal( Matrix4x4 local, float scale, Vector3 mirror )
	{
		var mm = Matrix4x4.CreateScale( mirror );
		var r = mm * local * mm;
		r.Translation *= scale;
		return r;
	}

	// The reflected rotation, which keeps frames right-handed.
	public static Quaternion Mirror( Quaternion q, Vector3 mirror )
	{
		float d = mirror.X * mirror.Y * mirror.Z;
		return new Quaternion( d * mirror.X * q.X, d * mirror.Y * q.Y, d * mirror.Z * q.Z, q.W );
	}

	static AnimationTake Take( AnimationTake take, MeshScene source, MeshScene result, Matrix4x4 model, Vector3 mirror )
	{
		var tracks = new List<BoneTrack>( take.Tracks.Count );
		foreach ( var t in take.Tracks )
		{
			int bone = source.Bones.FindIndex( b => b.Name == t.Bone );
			int node = source.Nodes.FindIndex( n => n.Name == t.Bone );
			bool root = bone >= 0 ? source.Bones[bone].Parent < 0 : node >= 0 && source.Nodes[node].Parent < 0;
			if ( !root )
			{
				tracks.Add( new BoneTrack
				{
					Bone = t.Bone,
					Positions = [.. t.Positions.Select( p => p * mirror )],
					Rotations = [.. t.Rotations.Select( q => Mirror( q, mirror ) )],
					Scales = [.. t.Scales],
				} );
				continue;
			}
			int parentNode = node >= 0 ? source.Nodes[node].Parent : -1;
			var parent = parentNode >= 0 ? result.Nodes[parentNode].World : model;
			var rotation = ParentRotation( parent, mirror );
			var parentScale = ParentScale( parent );
			tracks.Add( new BoneTrack
			{
				Bone = t.Bone,
				Positions = [.. t.Positions.Select( p => Vector3.Transform( p, parent ) )],
				Rotations = [.. t.Rotations.Select( q => Mirror( Quaternion.Concatenate( q, rotation ), mirror ) )],
				Scales = [.. t.Scales.Select( s => s * parentScale )],
			} );
		}
		return new AnimationTake { Name = take.Name, FrameRate = take.FrameRate, FrameCount = take.FrameCount, Tracks = tracks };
	}

	static float ParentScale( Matrix4x4 parent )
	{
		parent.Translation = Vector3.Zero;
		var s = MathF.Cbrt( MathF.Abs( parent.GetDeterminant() ) );
		return s < 1e-12f ? 1 : s;
	}

	static Quaternion ParentRotation( Matrix4x4 parent, Vector3 mirror )
	{
		parent.Translation = Vector3.Zero;
		var unmirrored = parent * Matrix4x4.CreateScale( mirror );
		float s = MathF.Cbrt( MathF.Abs( unmirrored.GetDeterminant() ) );
		if ( s < 1e-12f ) return Quaternion.Identity;
		return Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( unmirrored * ( 1 / s ) ) );
	}

	public static MeshSurface TransformSurface( MeshSurface s, Matrix4x4 m )
	{
		var r = s.Clone();
		var normalMatrix = FbxMeshLoader.NormalMatrix( m );
		bool mirrored = m.GetDeterminant() < 0;
		for ( int i = 0; i < r.Positions.Length; i++ ) r.Positions[i] = Vector3.Transform( r.Positions[i], m );
		for ( int i = 0; i < r.Normals.Length; i++ ) r.Normals[i] = FbxMeshLoader.SafeNormalize( Vector3.TransformNormal( r.Normals[i], normalMatrix ) );
		for ( int i = 0; i < r.Tangents.Length; i++ )
		{
			var t = r.Tangents[i];
			r.Tangents[i] = new Vector4( FbxMeshLoader.SafeNormalize( Vector3.TransformNormal( new Vector3( t.X, t.Y, t.Z ), m ) ), mirrored ? -t.W : t.W );
		}
		if ( mirrored ) r.Indices = Coordinates.ReverseWinding( r.Indices );
		foreach ( var morph in r.Morphs )
		{
			for ( int k = 0; k < morph.Vertices.Length; k++ )
			{
				int v = morph.Vertices[k];
				morph.Positions[k] = Vector3.TransformNormal( morph.Positions[k], m );
				if ( (uint)v < (uint)s.Normals.Length && morph.Normals[k] != Vector3.Zero )
					morph.Normals[k] = FbxMeshLoader.SafeNormalize( Vector3.TransformNormal( s.Normals[v] + morph.Normals[k], normalMatrix ) ) - r.Normals[v];
			}
		}
		return r;
	}
}

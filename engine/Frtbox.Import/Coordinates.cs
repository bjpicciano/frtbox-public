using System.Numerics;
using Frtbox.Assets;

namespace Frtbox.Import;

public static class Coordinates
{
	public const float MetresPerInch = Conventions.MetresPerInch;
	public const float InchesPerMetre = Conventions.InchesPerMetre;

	// ufbx's output for an FBX (after its axis settings) and OBJ are Y-up right-handed; file units are kept, as import_scale is the whole scale.
	// Evidence: a Blender export guide maps Blender to s&box as (−y, x, z), the same thing; sbox-scenestaging's Z-up spline meshes line up only with the file's axis settings honoured.
	public static Vector3 FromYUp( Vector3 v ) => new( v.Z, v.X, v.Y );

	public static Vector3 ToYUp( Vector3 v ) => new( v.Y, v.Z, v.X );

	public static int[] ReverseWinding( ReadOnlySpan<int> indices )
	{
		var r = new int[indices.Length];
		Conventions.ReverseWinding( indices, r );
		return r;
	}

	// The same formula as s&box's Rotation.From( pitch, yaw, roll ).
	public static Quaternion FromAngles( Vector3 pitchYawRoll )
	{
		float pitch = pitchYawRoll.X * MathF.PI / 360, yaw = pitchYawRoll.Y * MathF.PI / 360, roll = pitchYawRoll.Z * MathF.PI / 360;
		float sp = MathF.Sin( pitch ), cp = MathF.Cos( pitch ), sy = MathF.Sin( yaw ), cy = MathF.Cos( yaw ), sr = MathF.Sin( roll ), cr = MathF.Cos( roll );
		float srXcp = sr * cp, crXsp = cr * sp, crXcp = cr * cp, srXsp = sr * sp;
		return new Quaternion( srXcp * cy - crXsp * sy, crXsp * cy + srXcp * sy, crXcp * sy - srXsp * cy, crXcp * cy + srXsp * sy );
	}

	public static Matrix4x4 FromOriginAngles( Vector3 origin, Vector3 pitchYawRoll )
	{
		var m = Matrix4x4.CreateFromQuaternion( FromAngles( pitchYawRoll ) );
		m.Translation = origin;
		return m;
	}
}

using System.Numerics;

namespace Frtbox.Assets.Models;

// Mirroring keeps a frame right-handed (R becomes M·R·M); derived, not observed in s&box, as no model checked mirrors.
public readonly record struct ModelTransform( float Scale, bool MirrorX, bool MirrorY, bool MirrorZ )
{
	public static ModelTransform Identity { get; } = new( 1, false, false, false );

	public bool IsIdentity => Scale == 1 && !MirrorX && !MirrorY && !MirrorZ;

	public Vector3 Point( Vector3 v ) => new( (MirrorX ? -v.X : v.X) * Scale, (MirrorY ? -v.Y : v.Y) * Scale, (MirrorZ ? -v.Z : v.Z) * Scale );

	public Vector3 Size( Vector3 v ) => Vector3.Abs( v ) * MathF.Abs( Scale );

	public float Length( float v ) => v * MathF.Abs( Scale );

	public Vector3 Angles( Vector3 a )
	{
		// Reflection across the plane normal to X conjugates Ry and Rz (pitch, yaw); normal to Y: yaw, roll; normal to Z: pitch, roll.
		if ( MirrorX ) a = new Vector3( -a.X, -a.Y, a.Z );
		if ( MirrorY ) a = new Vector3( a.X, -a.Y, -a.Z );
		if ( MirrorZ ) a = new Vector3( -a.X, a.Y, -a.Z );
		return a;
	}
}

namespace Frtbox.Box3D;

// One byte like C's bool, so structs stay blittable; a C# bool field marshals as four bytes.
public readonly struct CBool( bool value )
{
	readonly byte value = value ? (byte)1 : (byte)0;

	public static implicit operator bool( CBool b ) => b.value != 0;
	public static implicit operator CBool( bool b ) => new( b );

	public override string ToString() => (value != 0).ToString();
}

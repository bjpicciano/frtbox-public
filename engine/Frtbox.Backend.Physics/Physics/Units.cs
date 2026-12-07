namespace Frtbox.Backend.Physics;

// Box3D runs in s&box's units and axes (inches, Z up); only quantities s&box states in SI convert
internal static class Units
{
	public const float MetresPerInch = 0.0254f;
	public const float InchesPerMetre = 1 / MetresPerInch;
	public const float CubicMetresPerCubicInch = MetresPerInch * MetresPerInch * MetresPerInch;
}

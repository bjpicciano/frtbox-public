using System.Runtime.CompilerServices;
using Borealis.Source2.Shaders;

namespace Borealis.Backend;

/// <summary>
/// Reads boolean shader attributes without a material. Checks the forward mode (or first available mode) with
/// default features, then falls back to module declarations.
/// </summary>
public static class ShaderDeclarations
{
	/// <summary>
	/// Marks effects that sample sun shadows away from visible surfaces, such as volumetric fog. Their shadow views
	/// retain all casters because the depth buffer does not bound the receivers.
	/// </summary>
	public const string ReadsSunShadowsOffSurfaces = "ReadsSunShadowsOffSurfaces";

	static readonly ConditionalWeakTable<ShaderFile, StrongBox<bool>> readsSunShadows = new();

	/// <summary>Returns the cached shadow declaration for a shader. Safe on any thread.</summary>
	public static bool ReadsSunShadows( ShaderFile shader )
		=> shader is not null && readsSunShadows.GetValue( shader, static s => new StrongBox<bool>( Declares( s, ReadsSunShadowsOffSurfaces ) ) ).Value;

	/// <summary>Whether <paramref name="shader"/> declares the bool attribute <paramref name="name"/> true.</summary>
	public static bool Declares( ShaderFile shader, string name ) => shader.ModuleAttribute( name ) ?? false;

}

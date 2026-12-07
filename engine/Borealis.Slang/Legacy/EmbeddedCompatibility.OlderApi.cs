using System.Text.RegularExpressions;

namespace Borealis.Slang;

public static partial class EmbeddedCompatibility
{
	/// <summary>
	/// Whether a program's text reads lights as s&amp;box's includes had them before a pixel's place on screen was a float4
	/// (<c>Light::Count( pos.xy )</c>, <c>Light::From( pos.xy, ... )</c>, <c>DynamicLight</c>,
	/// <c>AmbientLight::From( pos, screen.xy, normal )</c>). A project's own VFX <c>.shader</c> written then compiles with
	/// <see cref="Apply(string, Func{string, bool})"/>'s shims, as a package's does (<see cref="PassConverter.Convert"/>);
	/// one that doesn't is converted as it is, so its module and its compiled records stay what they were.
	/// </summary>
	public static bool UsesOlderLightApi( string body ) => OlderLightApi().IsMatch( body );

	/// <summary>
	/// Whether a program's text reads anything s&amp;box's includes had before and today's answer only through
	/// <see cref="Apply(string, Func{string, bool})"/>'s shims: the lights by the pixel's xy (<see cref="UsesOlderLightApi"/>),
	/// instancing.fxc's object-to-world matrix taken from the vertex input, the terrain's older names (its units per texel
	/// as <c>Resolution</c>, its height at a world position), or the material's common textures, which common/pixel.hlsl
	/// declared for every shader (<see cref="UsesCommonInputs"/>). A project's own VFX <c>.shader</c> that does gets the
	/// shims (<see cref="PassConverter.Convert"/>); one that doesn't is converted as it is.
	/// </summary>
	public static bool UsesOlderEngineApi( string body ) => UsesOlderLightApi( body )
		|| (InstancingMatrixUse().IsMatch( body ) && !InstancingMatrixDeclaration().IsMatch( body ))
		|| OlderTerrainApi().IsMatch( body )
		|| UsesCommonInputs( body );

	/// <summary>Whether a pixel program's text needs Material.CommonInputs.hlsl's declarations it doesn't include (<see cref="UsesCommonInputs"/>).</summary>
	public static bool NeedsCommonInputs( string body ) => UsesCommonInputs( body );

	// terrain/TerrainCommon.hlsl's older names: Terrain::Get().Resolution, and Terrain::GetHeight, which took a world position
	[GeneratedRegex( @"\bTerrain\s*::\s*Get\s*\(\s*\)\s*\.\s*Resolution\b|\bTerrain\s*::\s*GetHeight\s*\(" )]
	private static partial Regex OlderTerrainApi();

	[GeneratedRegex( @"\bDynamicLight\s*::|\b(?:Light|AmbientLight)\s*::\s*(?:Count|From)\s*\([^;]*?\.xy\b" )]
	private static partial Regex OlderLightApi();

	// Material::From given the pixel input alone
	[GeneratedRegex( @"\bMaterial\s*::\s*From\s*\(\s*\w+\s*\)" )]
	private static partial Regex MaterialFromInput();
}

using System.Linq;

namespace Borealis.Backend;

public sealed partial class BackendDevice
{
	/// <summary>
	/// The bool attributes a material of <paramref name="shader"/> with <paramref name="features"/> exports from its shader
	/// (<c>BoolAttribute( NeedsLightProbe, ... )</c>, a surface's <c>Attribute( "..." )</c>): what native's material answered
	/// from its shader's compiled combos, here read from the surface standing in for the shader. Null when it has none.
	/// </summary>
	public IReadOnlyDictionary<string, bool> DeclaredAttributes( string shader, IReadOnlyDictionary<string, int> features )
	{
		var tier = Surfaces;
		if ( string.IsNullOrEmpty( shader ) || tier.ConversionFor( shader ) is not { } surface || tier.Layout( surface ) is not { } compiled ) return null;
		return ConvertedMaterial.DeclaredAttributes( compiled.Path, features );
	}

	/// <summary>
	/// The vertex semantics (<c>PosXyz</c>, <c>LowPrecisionUv</c>, ...) a material of <paramref name="shader"/> with
	/// <paramref name="features"/> draws with, in its vertex input's order: what native's material reported from its vertex
	/// shader's input signature to code that builds vertex buffers for it (Hammer's meshes). Null when it has no surface.
	/// </summary>
	public IReadOnlyList<string> VertexSemantics( string shader, IReadOnlyDictionary<string, int> features )
	{
		var tier = Surfaces;
		if ( string.IsNullOrEmpty( shader ) || tier.ConversionFor( shader ) is not { } surface || tier.Layout( surface ) is not { } compiled ) return null;
		if ( ConvertedMaterial.ModuleOf( compiled.Path ) is not { } module ) return null;
		return [.. global::Borealis.Slang.MaterialInputs.Read( module, features ).DefaultVertexInputs.Select( i => i.Semantic ).Where( s => !SuppliedByTheRenderer.Contains( s ) ).Distinct()];
	}

	/// <summary>
	/// Inputs no vertex buffer built for a material carries: the instance's transform and a rigid object's bone, which the
	/// renderer streams per draw, and the uncompressed tangent, which the tangent frame (<c>OptionallyCompressedTangentFrame</c>) holds.
	/// </summary>
	static readonly HashSet<string> SuppliedByTheRenderer = new( ["InstanceTransformUv", "BlendIndices", "TangentU_SignV"], StringComparer.Ordinal );
}

using Borealis.Vulkan;
using Borealis.Source2.Compression;
using System.IO;

namespace Borealis.Source2.Shaders;

/// <summary>
/// One program of a shader (<c>CVfxProgramData</c>): its combos and rules, the variables it reads, the constant buffer
/// layouts and vertex input signatures it was compiled against, and its static combos, decompressed on demand.
/// </summary>
public sealed class ShaderProgram
{
	// f&rtbox: without the reader of a compiled program (its combos, rules, variables and SPIR-V): one is only ever a module's.
	readonly ulong[] comboIds;

	/// <summary>The shader it's part of.</summary>
	public ShaderFile Shader { get; }

	/// <summary>Which program it is.</summary>
	public ShaderProgramType Type { get; }

	/// <summary>The VCS version it was written with.</summary>
	public int VcsVersion { get; }

	/// <summary>Static combos, in id order (the first varies fastest).</summary>
	public ShaderCombo[] StaticCombos { get; }

	/// <summary>Dynamic combos, in id order.</summary>
	public ShaderCombo[] DynamicCombos { get; }

	/// <summary>
	/// The rules over its static combos: the features program's are the shader's feature rules (<c>FeatureRule</c>), which
	/// a material's feature values go through (<see cref="ShaderRule.Apply"/>).
	/// </summary>
	public ShaderRule[] StaticRules { get; } = [];

	/// <summary>Every variable the program can read; <see cref="VariableBinding.Variable"/> indexes it.</summary>
	public ShaderVariable[] Variables { get; }

	/// <summary>Constant buffers the engine fills, by name.</summary>
	public ConstantBufferLayout[] ConstantBuffers { get; }

	/// <summary>Vertex input signatures (vertex shaders); a static combo names one per dynamic combo.</summary>
	public InputElement[][] InputSignatures { get; }

	/// <summary>How many static combos survived the rules and were compiled.</summary>
	public int ComboCount => comboIds.Length;

	/// <summary>The ids of the compiled static combos, ascending.</summary>
	public ReadOnlySpan<ulong> ComboIds => comboIds;

	/// <summary>How many dynamic combos each static combo has before rules (the product of their ranges).</summary>
	public int DynamicComboCount { get; }

	/// <summary>
	/// A program for a stage compiled from a module (<see cref="IShaderModules"/>): its variables and constant buffers, no
	/// combos and no compiled static combos.
	/// </summary>
	internal ShaderProgram( ShaderFile shader, ShaderProgramType type, ShaderVariable[] variables, ConstantBufferLayout[] constantBuffers )
	{
		Shader = shader;
		Type = type;
		comboIds = [];
		StaticCombos = [];
		DynamicCombos = [];
		Variables = variables;
		ConstantBuffers = constantBuffers;
		InputSignatures = [];
		DynamicComboCount = 1;
	}

	/// <summary>
	/// A program a shader with only a module declares (<see cref="ShaderFile.FromModule"/>): its combos, no variables and no
	/// compiled static combos. Strides are set here, in order.
	/// </summary>
	internal ShaderProgram( ShaderFile shader, ShaderProgramType type, ShaderCombo[] staticCombos, ShaderCombo[] dynamicCombos )
		: this( shader, type, Array.Empty<ShaderVariable>(), Array.Empty<ConstantBufferLayout>() )
	{
		StaticCombos = WithStrides( staticCombos );
		DynamicCombos = WithStrides( dynamicCombos );
		var count = 1L;
		foreach ( var combo in DynamicCombos ) count *= combo.Count;
		DynamicComboCount = (int)count;
	}

	static ShaderCombo[] WithStrides( ShaderCombo[] combos )
	{
		ulong stride = 1;
		foreach ( var combo in combos )
		{
			combo.Stride = stride;
			stride *= (ulong)combo.Count;
		}

		return combos;
	}

	/// <summary>Whether static combo <paramref name="id"/> was compiled (rules skip some).</summary>
	public bool HasCombo( ulong id ) => Array.BinarySearch( comboIds, id ) >= 0;

	/// <inheritdoc/>
	public override string ToString() => $"{Shader.Name} {Type}";
}

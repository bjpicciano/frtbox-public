using Borealis.Vulkan;
using System.Buffers.Binary;
using System.IO;

namespace Borealis.Source2.Shaders;

/// <summary>
/// One compiled static combo of a program (<c>CVfxStaticComboData</c>): for each dynamic combo, the variables it sets,
/// where its material constant buffer goes, its shader and (pixel shaders) its render state.
/// </summary>
public sealed class StaticCombo
{
	// f&rtbox: without the reader of a compiled static combo and its bytecode (ReadBindings, ShaderBytecode.Read).
	readonly DynamicCombo[] dynamicById;

	/// <summary>The program it belongs to.</summary>
	public ShaderProgram Program { get; }

	/// <summary>Its id.</summary>
	public ulong Id { get; }

	/// <summary>Every variable any of its dynamic combos uses.</summary>
	public VariableBinding[] Used { get; }

	/// <summary>Shader attributes it exports (<c>BoolAttribute( translucent, true )</c>...).</summary>
	public ShaderAttribute[] Attributes { get; }

	/// <summary>Size of the material constant buffer, in bytes; 0 for none.</summary>
	public int ConstantBufferSize { get; }

	/// <summary>Its distinct shaders; null where a combo has none (a depth-only pixel shader).</summary>
	public ShaderBytecode[] Shaders { get; }

	/// <summary>The dynamic combos that were compiled.</summary>
	public DynamicCombo[] DynamicCombos { get; }

	/// <summary>The one static combo of a stage compiled from a module, with its material constant buffer's size.</summary>
	internal StaticCombo( ShaderProgram program, int constantBufferSize )
	{
		Program = program;
		Used = [];
		Attributes = [];
		Shaders = [];
		DynamicCombos = [];
		dynamicById = [];
		ConstantBufferSize = constantBufferSize;
	}

	/// <summary>A dynamic combo by id, or null if rules skipped it.</summary>
	public DynamicCombo Dynamic( ulong id ) => id < (ulong)dynamicById.Length ? dynamicById[id] : null;
}

/// <summary>
/// One compiled dynamic combo of a static combo.
/// </summary>
public sealed class DynamicCombo
{
	/// <summary>Its id.</summary>
	public ulong Id { get; init; }

	/// <summary>Its shader, or null for none (a depth-only pixel shader).</summary>
	public ShaderBytecode Shader { get; init; }

	/// <summary>The variables it reads and where: texture and sampler registers, constant offsets, buffers.</summary>
	public VariableBinding[] Variables { get; init; }

	/// <summary>The material constant buffer's <c>b</c> register and set, or (-1, -1) for none.</summary>
	public (int Slot, int Set) ConstantBuffer { get; init; }

	/// <summary>The vertex inputs it reads, by semantic (vertex shaders).</summary>
	public InputElement[] InputSignature { get; init; }

	/// <summary>Its fixed render state (pixel shaders); parts that are dynamic come from render-state variables.</summary>
	public ShaderRenderState RenderState { get; init; }
}

/// <summary>
/// One shader module (<c>CVfxShaderFileVulkan</c>): SPIR-V, the vertex attribute map, entry point naming and
/// specialization constants. A version 6 reference to a shared module is resolved when it's read.
/// </summary>
public sealed class ShaderBytecode
{
	/// <summary>The SPIR-V.</summary>
	public byte[] Spirv { get; private init; }

	/// <summary>
	/// Each vertex input location's semantic, <c>usage &lt;&lt; 4 | index</c> (<c>SemanticUsageVulkan_t</c>: position 0,
	/// blend weight 1, blend indices 2, normal 3, psize 4, texcoord 5, tangent 6, binormal 7, positiont 8, color 9).
	/// </summary>
	public byte[] AttributeMap { get; private init; }

	/// <summary>Entry points are named by stage (<c>MainVs</c>, <c>MainPs</c>...) rather than <c>main</c>.</summary>
	public bool StageEntryNames { get; private init; }

	/// <summary>Specialization constants to set when making a pipeline.</summary>
	public SpecializationConstant[] Constants { get; private init; }

	/// <summary>Compute thread group size.</summary>
	public (int X, int Y, int Z) ThreadGroupSize { get; private init; }

	/// <summary>A required subgroup size, or 0.</summary>
	public int RequiredSubgroupSize { get; private init; }

	/// <summary>
	/// Append and consume buffers' hidden counters (<c>HiddenUAVCounter_t</c>): the <c>u</c> register of the buffer each
	/// counts, and the counter's own <c>u</c> register, in the buffer's set.
	/// </summary>
	public (int Buffer, int Counter)[] HiddenCounters { get; private init; } = [];

	/// <summary>The shared module a reference resolved to, so modules can be made once per shared module.</summary>
	public ShaderBytecode Shared { get; private set; }

	/// <summary>SPIR-V compiled from a module, its entry points named by stage.</summary>
	internal static ShaderBytecode FromModule( ModuleStage stage )
	{
		var module = new ShaderBytecode
		{
			Spirv = stage.Spirv,
			AttributeMap = stage.AttributeMap ?? [],
			StageEntryNames = true,
			Constants = stage.Constants ?? [],
			ThreadGroupSize = stage.ThreadGroupSize,
		};

		module.Shared = module;
		return module;
	}

	/// <summary>The entry point for a stage.</summary>
	public string EntryPoint( ShaderProgramType stage ) => !StageEntryNames ? "main" : stage switch
	{
		ShaderProgramType.Vertex => "MainVs",
		ShaderProgramType.Pixel => "MainPs",
		ShaderProgramType.Geometry => "MainGs",
		ShaderProgramType.Hull => "MainHs",
		ShaderProgramType.Domain => "MainDs",
		ShaderProgramType.Compute => "MainCs",
		ShaderProgramType.Task => "MainTs",
		ShaderProgramType.Mesh => "MainMs",
		_ => "main",
	};
}

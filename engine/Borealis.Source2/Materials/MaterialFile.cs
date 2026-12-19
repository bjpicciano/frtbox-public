using Borealis.Source2.Models;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;

namespace Borealis.Source2.Materials;

/// <summary>
/// A compiled material (<c>.vmat_c</c>): its shader and parameters, from the KV3 in its <c>DATA</c> block
/// (<c>CMaterialLayer</c>'s <c>m_intParams</c>, <c>m_floatParams</c>, <c>m_vectorParams</c>, <c>m_textureParams</c>
/// and attributes). Features (<c>F_*</c>) are int parameters; textures are compiled <c>.vtex</c> paths.
/// </summary>
/// <remarks>
/// Read as <c>CMaterial2::CreateMaterialFromResource</c> reads <c>MaterialResourceData_t</c>: a parameter named twice is
/// its first (<c>FindParamByName</c>), an attribute named twice its last (each one set over the one before), and the texture
/// parameters of the old grime shaders take the names they were renamed to.
/// </remarks>
public sealed partial class MaterialFile
{
	// f&rtbox: partial for the constructor of a material made in code (MaterialFile.Empty.cs). Without the reader of a compiled
	// .vmat_c (Read, Load).
	/// <summary>The material's own path.</summary>
	public string Name { get; init; }

	/// <summary>The shader, <c>shaders/complex.shader</c>.</summary>
	public string Shader { get; init; }

	/// <summary>Int parameters: features and int/bool constants.</summary>
	public IReadOnlyDictionary<string, int> Ints { get; init; }

	/// <summary>Float parameters.</summary>
	public IReadOnlyDictionary<string, float> Floats { get; init; }

	/// <summary>Vector parameters (four components).</summary>
	public IReadOnlyDictionary<string, float[]> Vectors { get; init; }

	/// <summary>Texture parameters: compiled texture paths by shader variable (<c>g_tColor</c>).</summary>
	public IReadOnlyDictionary<string, string> Textures { get; init; }

	/// <summary>Int attributes (<c>RepresentativeTextureWidth</c>...).</summary>
	public IReadOnlyDictionary<string, int> IntAttributes { get; init; }

	/// <summary>Float attributes.</summary>
	public IReadOnlyDictionary<string, float> FloatAttributes { get; init; }

	/// <summary>Vector attributes (four components).</summary>
	public IReadOnlyDictionary<string, float[]> VectorAttributes { get; init; }

	/// <summary>Texture attributes: compiled texture paths.</summary>
	public IReadOnlyDictionary<string, string> TextureAttributes { get; init; }

	/// <summary>String attributes.</summary>
	public IReadOnlyDictionary<string, string> StringAttributes { get; init; }

	/// <summary>The render attributes its shader reads (<c>m_renderAttributesUsed</c>).</summary>
	public IReadOnlyList<string> RenderAttributesUsed { get; init; }

	/// <summary>
	/// The shader version it was compiled for (<c>m_shaderVersion</c>), which shaders read as <c>Source( ShaderVersion )</c>:
	/// blendable's version 1 packs normal and roughness together, 0 is the older layout.
	/// </summary>
	public int ShaderVersion { get; init; }

	/// <summary>
	/// The material's value for a shader variable, as floats: an int, float or vector parameter by name, in that order as
	/// native finds them; null if it doesn't set one.
	/// </summary>
	public float[] Value( string name )
	{
		if ( scalars is { } cached && cached.TryGetValue( name, out var made ) ) return made;
		if ( Ints.TryGetValue( name, out var i ) ) return Scalars.GetOrAdd( name, [i] );
		if ( Floats.TryGetValue( name, out var f ) ) return Scalars.GetOrAdd( name, [f] );
		if ( Vectors.TryGetValue( name, out var v ) ) return v;
		return null;
	}

	// Cache scalar arrays for repeated constant writes. Callers share them like vector arrays. Made on first use: a
	// concurrent dictionary is a few hundred bytes to kilobytes, and most loaded materials never read a scalar this way.
	ConcurrentDictionary<string, float[]> scalars;
	ConcurrentDictionary<string, float[]> Scalars
		=> LazyInitializer.EnsureInitialized( ref scalars, static () => new ConcurrentDictionary<string, float[]>( 1, 4, StringComparer.OrdinalIgnoreCase ) );

	// Parameter and attribute names repeat across every material of a shader; each loaded material keeps its own copy
	// of them otherwise. Bounded, in case content makes up names without end.
	static readonly ConcurrentDictionary<string, string> names = new( StringComparer.Ordinal );
	const int MaxNames = 16384;

	static string Shared( string name )
	{
		if ( name.Length > 128 ) return name;
		if ( names.TryGetValue( name, out var shared ) ) return shared;
		return names.Count < MaxNames ? names.GetOrAdd( name, name ) : name;
	}

	/// <inheritdoc/>
	public override string ToString() => Name;
}

using System;
using System.Collections.Generic;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Render;

internal sealed class MaterialSystem : IMaterialSystem2Static
{
	public static event Action<Material> Created;

	static Material Track( Material m )
	{
		Created?.Invoke( m );
		return m;
	}

	IIMaterial IMaterialSystem2Static.CreateRawMaterial( string materialName, string shader, bool anonymous )
		=> Track( new Material( ResourceName( materialName ), shader, anonymous ) );

	// As native's: .vmat appended when missing, whatever dots the name has (Blender's mymaterial.001)
	internal static string ResourceName( string name )
		=> string.IsNullOrEmpty( name ) || name.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) ? name : name + ".vmat";

	static int copies;

	// Each copy a name of its own, as native gives it: the engine finds a copy by its name
	IIMaterial IMaterialSystem2Static.CreateProceduralMaterialCopy( IIMaterial source, int resourceType, bool recreateStaticBuffers )
		=> source is Material m ? Track( m.Copy( $"{m.Name}_copy{System.Threading.Interlocked.Increment( ref copies )}" ) ) : null;

	static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> aliases = new( StringComparer.OrdinalIgnoreCase );

	public static IReadOnlyDictionary<string, string> Aliases => aliases;

	void IMaterialSystem2Static.SetShaderAlias( string shaderName, string standsFor )
	{
		if ( !string.IsNullOrEmpty( shaderName ) && !string.IsNullOrEmpty( standsFor ) ) aliases[shaderName] = standsFor;
	}
}

internal interface IShaderName
{
	string ShaderPath { get; }
}

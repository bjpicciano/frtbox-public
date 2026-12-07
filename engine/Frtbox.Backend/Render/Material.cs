using System;
using System.Collections.Generic;
using System.Threading;
using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Render;

// Every host has it, so a dedicated server keeps material names and parameters; drawing with one is the render module's
internal sealed class Material : NativeResource, IIMaterial
{
	readonly Dictionary<string, string> strings = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Vector4> vectors = new( StringComparer.OrdinalIgnoreCase );
	int version;

	public string Name { get; }

	public bool Anonymous { get; }

	public string ShaderName => strings.GetValueOrDefault( "shader", "" );

	public INativeResource ShaderObject { get; }

	public RenderAttributes Attributes { get; } = new();

	public IReadOnlyDictionary<string, string> Strings => strings;
	public IReadOnlyDictionary<string, Vector4> Vectors => vectors;

	public int Version => version;

	public object Realization { get; set; }

	public bool Error { get; set; }

	public Guid Guid { get; set; }

	bool INativeResource.IsError => Error;
	Guid INativeResource.ResourceGuid => Guid;

	public event Action<Material> Freed;

	public Material( string name, string shader, bool anonymous, INativeResource shaderObject = null )
	{
		Name = name ?? "";
		Anonymous = anonymous;
		ShaderObject = shaderObject;
		strings["shader"] = shader ?? "";
	}

	public Material Copy( string name )
	{
		var copy = new Material( name, ShaderName, true, ShaderObject );
		foreach ( var (k, v) in strings ) copy.strings[k] = v;
		foreach ( var (k, v) in vectors ) copy.vectors[k] = v;
		((ICRenderAttributes)Attributes).MergeToPtr( copy.Attributes );
		return copy;
	}

	// An anonymous material is unreachable once managed lets go of it; a named one can be found again by name.
	protected override void OnUnreferenced()
	{
		if ( Anonymous ) Free();
	}

	protected override void OnFree()
	{
		Freed?.Invoke( this );
		// Managed code may still hold the attributes it was handed; they let go of their textures but stay valid
		Attributes.DropValues();
		base.OnFree();
	}

	void Changed() => version++;

	string IIMaterial.GetName() => Name;

	ICRenderAttributes IIMaterial.GetRenderAttributes() => Attributes;

	// Native answered these from the shader's compiled combos; the render module answers from the shader's source, and none does on a dedicated server
	internal static Func<Material, IReadOnlyDictionary<string, bool>> ShaderAttributes { get; set; }

	public IReadOnlyDictionary<string, int> Features
	{
		get
		{
			var features = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (k, v) in vectors )
			{
				if ( k.StartsWith( "F_", StringComparison.OrdinalIgnoreCase ) ) features[k] = (int)MathF.Ceiling( v.x );
			}

			return features;
		}
	}

	internal static Func<Material, IReadOnlyList<string>> ShaderVertexSemantics { get; set; }

	string IIMaterial.GetVertexInputSemantics() => ShaderVertexSemantics?.Invoke( this ) is { Count: > 0 } semantics ? string.Join( ",", semantics ) : null;

	sealed record DeclaredAttributes( int Version, IReadOnlyDictionary<string, bool> Attributes );

	DeclaredAttributes declaredAttributes = new( -1, null );

	// By token, as the engine asks: a literal's spelling may not be kept
	bool? FromShader( StringToken name )
	{
		if ( name.Value == 0 || ShaderAttributes is not { } read ) return null;

		// Read again only when a parameter (the shader, a feature) changed: the engine asks as it draws
		var known = Volatile.Read( ref declaredAttributes );
		if ( known.Version != version )
		{
			known = new DeclaredAttributes( version, read( this ) );
			Volatile.Write( ref declaredAttributes, known );
		}

		if ( known.Attributes is not { Count: > 0 } declared ) return null;
		foreach ( var (key, value) in declared )
		{
			if ( new StringToken( key ).Value == name.Value ) return value;
		}

		return null;
	}

	bool IIMaterial.GetBoolAttributeOrDefault( StringToken name, bool fallback )
		=> Attributes.TryGet( name, AttributeKind.Bool, out var v ) ? v.Integer != 0 : FromShader( name ) ?? fallback;

	int IIMaterial.GetIntAttributeOrDefault( StringToken name, int fallback )
		=> Attributes.TryGet( name, AttributeKind.Int, out var v ) ? (int)v.Integer : FromShader( name ) is { } declared ? (declared ? 1 : 0) : fallback;
	float IIMaterial.GetFloatAttributeOrDefault( StringToken name, float fallback ) => Attributes.TryGet( name, AttributeKind.Float, out var v ) ? v.Vector.x : fallback;
	string IIMaterial.GetStringAttribute( StringToken name ) => Attributes.TryGet( name, AttributeKind.String, out var v ) ? v.Object as string : null;

	// The physics module's index of a surface's name, -1 for none; unset on a host without the module
	internal static Func<string, int> SurfaceIndex { get; set; }

	int IIMaterial.GetPhysicsSurfaceProperties()
		=> SurfaceIndex is { } find && Attributes.TryGet( new StringToken( "PhysicsSurfaceProperties" ), AttributeKind.String, out var v ) && v.Object is string { Length: > 0 } name ? find( name ) : -1;

	bool IIMaterial.HasParam( string name ) => name is not null && (strings.ContainsKey( name ) || vectors.ContainsKey( name ));

	void IIMaterial.Set( string name, string value )
	{
		if ( name is null ) return;
		strings[name] = value ?? "";
		Changed();
	}

	string IIMaterial.GetString( string name, string fallback ) => name is not null && strings.TryGetValue( name, out var v ) ? v : fallback;

	void IIMaterial.Set( string name, Vector4 value )
	{
		if ( name is null ) return;
		vectors[name] = value;
		Changed();
	}

	Vector4 IIMaterial.GetVector4( string name ) => name is not null ? vectors.GetValueOrDefault( name ) : default;

	void IIMaterial.SetEdited( bool b ) { }

	// Static combos are compiled into native's shaders; ours select variants from the parameters each draw.
	void IIMaterial.ReloadStaticCombos() => Changed();
}

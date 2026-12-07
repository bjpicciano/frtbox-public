using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Frtbox.Assets.Materials;
using Frtbox.Backend.Render;
using Sandbox;

using Material = Frtbox.Backend.Render.Material;

namespace Frtbox.Backend.Resources;

internal sealed class MaterialFactory : IResourceFactory
{
	public ResourceEntry Create( string path, Guid guid ) => new MaterialEntry( path, guid );

	public void Prefetch( string path )
	{
		if ( ResourcesModule.MaterialsAhead ) ResourcesModule.Content?.BuildMaterialAhead( path );
	}
}

internal sealed class MaterialEntry : ResourceEntry
{
	readonly Material material;
	string[] sources = [];
	string[] missing = [];

	int rootsVersion = ResourceRoots.Version;

	public MaterialEntry( string path, Guid guid ) : base( ResourceKind.Material, path, guid )
	{
		material = new Material( path, "shaders/complex.shader", false ) { Guid = guid };
		Fill();
	}

	public Material Material => material;

	public override INativeResource Resource => material;

	public override IReadOnlyCollection<string> Sources => sources;

	public override IReadOnlyCollection<string> Missing => missing;

	void Fill()
	{
		var importer = Importers.Current;
		var full = Path.Length == 0 ? null : importer?.Resolve( Path );
		sources = full is null ? [] : [full];
		missing = full is null && Path.Length > 0 && importer is not null ? [Frtbox.Assets.Paths.AssetPath.Normalize( Path )] : [];

		material.Error = full is null;
		if ( material.Error && Path.Length > 0 ) ModelFactory.Log.Warning( $"{Path}: not found; using the error material" );

		var m = (Bindings.IIMaterial)material;
		MaterialSource source = null;
		if ( full is not null )
		{
			try
			{
				source = MaterialReader.ReadFile( full, Path );
				if ( source.ShaderPath.Length > 0 ) m.Set( "shader", source.ShaderPath );
				foreach ( var (name, value) in source.Scalars ) m.Set( name, new Vector4( value, 0, 0, 0 ) );
				foreach ( var (name, value) in source.Vectors ) m.Set( name, new Vector4( At( value, 0 ), At( value, 1 ), At( value, 2 ), At( value, 3 ) ) );
				foreach ( var (name, value) in source.Features ) m.Set( name, new Vector4( value, 0, 0, 0 ) );
				foreach ( var (name, value) in source.Strings ) m.Set( name, value );
				// On every host: a mesh's collision takes its faces' surfaces from their materials (IMaterial.GetPhysicsSurfaceProperties)
				material.Attributes.Set( new StringToken( "PhysicsSurfaceProperties" ), AttributeKind.String, new AttributeValue { Object = source.PhysicsSurface ?? "" } );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or InvalidDataException )
			{
				material.Error = true;
				ModelFactory.Log.Warning( $"{Path} could not be read ({e.Message}); using the error material" );
			}

			// Not on the dedicated server: compiling for the shader's module takes Slang, and nothing there draws or reads a texture
			if ( !material.Error && !Runtime.Mode.HasFlag( HostMode.Server ) && ResourcesModule.Content?.LoadMaterial( Path ) is { } compiled )
			{
				foreach ( var (name, texture) in compiled.Textures ) m.Set( name, texture );
				sources = [.. sources, .. compiled.Textures.Values.SelectMany( ResourcesModule.Content.GeneratedInputs ).Distinct( StringComparer.OrdinalIgnoreCase )];
				missing = [.. compiled.Textures.Values.SelectMany( ResourcesModule.Content.MissingGeneratedInputs ).Distinct( StringComparer.OrdinalIgnoreCase )];
				if ( ResourcesModule.Content.FailedShader( Path ) is { } shader )
				{
					if ( importer?.Resolve( shader ) is { } shaderFile ) sources = [.. sources, shaderFile];
					else missing = [.. missing, Frtbox.Assets.Paths.AssetPath.Normalize( shader )];
				}
				if ( compiled.TextureAttributes.TryGetValue( "RepresentativeTexture", out var first ) ) m.Set( "RepresentativeTexture", first );
				foreach ( var (name, value) in compiled.IntAttributes )
				{
					var token = new StringToken( name );
					material.Attributes.Set( token, AttributeKind.Int, new AttributeValue { Integer = value, Vector = new Vector4( value, 0, 0, 0 ) } );
					material.Attributes.Set( token, AttributeKind.Bool, new AttributeValue { Integer = value != 0 ? 1 : 0, Vector = new Vector4( value != 0 ? 1 : 0, 0, 0, 0 ) } );
				}
			}
		}
	}

	static float At( float[] v, int i ) => i < v.Length ? v[i] : 0;

	public override void Refresh()
	{
		if ( !material.Error || Path.Length == 0 || rootsVersion == ResourceRoots.Version ) return;
		lock ( this )
		{
			if ( rootsVersion == ResourceRoots.Version ) return;
			Reload();
		}
	}

	public override void Reload()
	{
		rootsVersion = ResourceRoots.Version;
		Fill();
	}
}

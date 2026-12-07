using System.Globalization;
using Frtbox.Assets.KeyValues;
using Frtbox.Assets.Paths;

namespace Frtbox.Assets.Materials;

public static class MaterialReader
{
	public static MaterialSource ReadFile( string fullPath, string? sourcePath = null )
	{
		var (text, stamp) = FileStamp.Read( fullPath );
		var material = Parse( text, sourcePath ?? fullPath );
		if ( material.Document is { } document ) document.Stamp = stamp;
		return material;
	}

	public static MaterialSource Parse( string text, string sourcePath )
	{
		if ( Kv3Reader.HasHeader( text ) )
		{
			Kv3Document document;
			try
			{
				document = Kv3Reader.Parse( text );
			}
			catch ( KVParseException e )
			{
				return Failed( sourcePath, MaterialSyntax.Kv3, e );
			}

			var root = document.RootObject ?? new KVObject();
			var layer = root.GetObject( "Layer0" ) ?? root;
			return Read( layer, MaterialSyntax.Kv3, sourcePath, document );
		}

		KeyValues1Document kv;
		try
		{
			kv = KeyValues1Reader.ReadDocument( text );
		}
		catch ( KVParseException e )
		{
			return Failed( sourcePath, MaterialSyntax.KeyValues1, e );
		}

		// The material is the first block (Layer0); directives before it apply to it.
		KVObject? layer0 = null;
		var directives = new List<KVProperty>();
		foreach ( var p in kv.Root.Properties )
		{
			if ( p.Value is KVObject block && layer0 is null ) layer0 = block;
			else if ( p.Key.StartsWith( '#' ) ) directives.Add( p );
		}

		if ( layer0 is null )
		{
			var empty = new MaterialSource { SourcePath = sourcePath, Syntax = MaterialSyntax.KeyValues1, Document = kv };
			empty.Report( AssetDiagnosticSeverity.Error, "no-layer", "No material block (Layer0)" );
			return empty;
		}

		var material = Read( layer0, MaterialSyntax.KeyValues1, sourcePath, kv );
		foreach ( var directive in directives ) AddInclude( material, directive );
		return material;
	}

	static MaterialSource Failed( string sourcePath, MaterialSyntax syntax, KVParseException e )
	{
		var failed = new MaterialSource { SourcePath = sourcePath, Syntax = syntax };
		failed.Report( AssetDiagnosticSeverity.Error, "parse-error", e.Message );
		return failed;
	}

	// A name written twice keeps its first value, as Valve's KeyValues lookups do.
	static MaterialSource Read( KVObject layer, MaterialSyntax syntax, string sourcePath, ISourceDocument document )
	{
		var material = new MaterialSource { SourcePath = sourcePath, Syntax = syntax, Document = document, Layer = layer };
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		foreach ( var p in layer.Properties )
		{
			var name = p.Key;
			var value = p.Value;

			if ( name.StartsWith( '#' ) )
			{
				AddInclude( material, p );
				continue;
			}

			if ( !seen.Add( name ) )
			{
				material.Report( AssetDiagnosticSeverity.Warning, "duplicate-key", $"{name} is written more than once; the first is used" );
				continue;
			}

			if ( value is KVObject block )
			{
				ReadBlock( material, name, block, p );
				continue;
			}

			if ( name.Equals( "shader", StringComparison.OrdinalIgnoreCase ) )
			{
				material.Shader = value.AsString() ?? "";
				material.ShaderPath = ShaderSourcePath( material.Shader );
				material.Reference( material.ShaderPath, AssetReferenceKind.Shader, "shader" );
				material.Parameters.Add( (name, MaterialParameterCategory.Shader) );
				continue;
			}

			material.Parameters.Add( (name, ReadParameter( material, name, value )) );
		}

		if ( material.Shader.Length == 0 && !material.HasErrors )
			material.Report( AssetDiagnosticSeverity.Warning, "no-shader", "The material names no shader" );

		return material;
	}

	static void AddInclude( MaterialSource material, KVProperty directive )
	{
		var path = directive.Value.AsString() ?? "";
		material.Includes.Add( path );
		material.Parameters.Add( (directive.Key, MaterialParameterCategory.Include) );
		material.Reference( path, AssetReferenceKind.Material, directive.Key );
	}

	static void ReadBlock( MaterialSource material, string name, KVObject block, KVProperty property )
	{
		Dictionary<string, string>? target = null;
		MaterialParameterCategory category;
		switch ( name.ToLowerInvariant() )
		{
			case "attributes": target = material.Attributes; category = MaterialParameterCategory.Attribute; break;
			case "systemattributes": target = material.SystemAttributes; category = MaterialParameterCategory.SystemAttribute; break;
			case "toolattributes": target = material.ToolAttributes; category = MaterialParameterCategory.ToolAttribute; break;
			case "dynamicparams": target = material.DynamicExpressions; category = MaterialParameterCategory.DynamicExpression; break;
			default:
				material.PreservedBlocks.Add( property );
				material.Parameters.Add( (name, MaterialParameterCategory.PreservedBlock) );
				return;
		}

		foreach ( var p in block.Properties )
		{
			var text = p.Value.AsString();
			if ( text is null )
			{
				material.Report( AssetDiagnosticSeverity.Info, "nested-block", $"{name}/{p.Key} is a block; kept in the document only" );
				continue;
			}

			if ( category == MaterialParameterCategory.DynamicExpression ) text = text.Replace( "\\n", "\n" ).Trim();
			if ( !target.TryAdd( p.Key, text ) )
			{
				material.Report( AssetDiagnosticSeverity.Warning, "duplicate-key", $"{name}/{p.Key} is written more than once; the first is used" );
				continue;
			}
			material.Parameters.Add( ($"{name}/{p.Key}", category) );
		}
	}

	static MaterialParameterCategory ReadParameter( MaterialSource material, string name, KVValue value )
	{
		if ( name.StartsWith( "F_", StringComparison.OrdinalIgnoreCase ) )
		{
			material.Features[name] = value.TryGetLong( out var f ) ? (int)f : 0;
			return MaterialParameterCategory.Feature;
		}

		var text = value.AsString();
		bool textureName = IsTextureParameter( name );

		if ( value is KVArray array )
		{
			var numbers = new float[array.Count];
			bool numeric = true;
			for ( int i = 0; i < array.Count && numeric; i++ )
			{
				numeric = array[i].TryGetDouble( out var d );
				numbers[i] = (float)d;
			}

			if ( numeric )
			{
				if ( textureName ) return AddTexture( material, name, null, numbers );
				material.Vectors[name] = numbers;
				return MaterialParameterCategory.Vector;
			}

			material.Strings[name] = string.Join( ' ', array.Select( x => x.AsString() ) );
			return MaterialParameterCategory.String;
		}

		if ( text is null ) return MaterialParameterCategory.String;
		var trimmed = text.Trim();

		if ( trimmed.StartsWith( '[' ) && TryVector( trimmed, out var vector ) )
		{
			if ( textureName ) return AddTexture( material, name, null, vector );
			material.Vectors[name] = vector;
			return MaterialParameterCategory.Vector;
		}

		if ( value is not KVString && value.TryGetDouble( out var number ) || double.TryParse( trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out number ) )
		{
			material.Scalars[name] = (float)number;
			return MaterialParameterCategory.Scalar;
		}

		if ( textureName || (trimmed.Length > 0 && (AssetPath.IsImage( trimmed ) || AssetPath.Extension( AssetPath.Normalize( trimmed ) ) == "vtex")) )
		{
			if ( trimmed.Length == 0 )
			{
				material.Strings[name] = text;
				return MaterialParameterCategory.String;
			}
			return AddTexture( material, name, trimmed, null );
		}

		if ( TryVector( trimmed, out vector ) && vector.Length > 1 )
		{
			material.Vectors[name] = vector;
			return MaterialParameterCategory.Vector;
		}

		material.Strings[name] = text;
		if ( AssetPath.LooksLikeResourcePath( trimmed ) ) material.Reference( trimmed, AssetReferenceKind.Resource, name );
		return MaterialParameterCategory.String;
	}

	static MaterialParameterCategory AddTexture( MaterialSource material, string name, string? path, float[]? constant )
	{
		var (role, layer) = TextureRole( name );
		material.Textures.Add( new MaterialTexture( name, role, layer, path, constant ) );
		if ( path is not null ) material.Reference( path, AssetReferenceKind.Texture, name );
		return MaterialParameterCategory.Texture;
	}

	static bool TryVector( string text, out float[] vector )
	{
		Span<double> values = stackalloc double[16];
		if ( !KVVector.TryParse( text, values, out int count ) || count > 16 )
		{
			vector = [];
			return false;
		}

		vector = new float[count];
		for ( int i = 0; i < count; i++ ) vector[i] = (float)values[i];
		return true;
	}

	static bool IsTextureParameter( string name ) =>
		name.StartsWith( "Texture", StringComparison.OrdinalIgnoreCase ) || name.StartsWith( "g_t", StringComparison.Ordinal );

	static readonly (string Name, MaterialTextureRole Role)[] RoleNames =
	[
		("Color", MaterialTextureRole.Color), ("BaseColor", MaterialTextureRole.Color), ("Albedo", MaterialTextureRole.Color), ("Diffuse", MaterialTextureRole.Color),
		("Normal", MaterialTextureRole.Normal), ("NormalMap", MaterialTextureRole.Normal),
		("Roughness", MaterialTextureRole.Roughness), ("Rough", MaterialTextureRole.Roughness),
		("Metalness", MaterialTextureRole.Metalness), ("Metal", MaterialTextureRole.Metalness), ("Metallic", MaterialTextureRole.Metalness),
		("AmbientOcclusion", MaterialTextureRole.AmbientOcclusion), ("AO", MaterialTextureRole.AmbientOcclusion), ("Occlusion", MaterialTextureRole.AmbientOcclusion),
		("TintMask", MaterialTextureRole.TintMask),
		("SelfIllumMask", MaterialTextureRole.SelfIllumMask), ("SelfIllum", MaterialTextureRole.SelfIllumMask), ("Emission", MaterialTextureRole.SelfIllumMask), ("Emissive", MaterialTextureRole.SelfIllumMask),
		("Translucency", MaterialTextureRole.Translucency), ("Opacity", MaterialTextureRole.Translucency), ("Alpha", MaterialTextureRole.Translucency),
		("Glossiness", MaterialTextureRole.Glossiness), ("Gloss", MaterialTextureRole.Glossiness),
		("Detail", MaterialTextureRole.Detail), ("DetailMask", MaterialTextureRole.DetailMask),
		("NormalDetail", MaterialTextureRole.NormalDetail), ("DetailNormal", MaterialTextureRole.NormalDetail),
		("BentNormal", MaterialTextureRole.BentNormal),
		("BlendMask", MaterialTextureRole.BlendMask), ("Blend", MaterialTextureRole.BlendMask),
		("Height", MaterialTextureRole.Height), ("Displacement", MaterialTextureRole.Height),
		("Specular", MaterialTextureRole.Specular),
		("TransmissiveMask", MaterialTextureRole.Transmission), ("TransmissiveColor", MaterialTextureRole.Transmission), ("Transmission", MaterialTextureRole.Transmission),
		("TintLookup", MaterialTextureRole.TintLookup),
	];

	public static (MaterialTextureRole Role, char? Layer) TextureRole( string parameter )
	{
		var name = parameter;
		if ( name.StartsWith( "Texture", StringComparison.OrdinalIgnoreCase ) ) name = name[7..];
		else if ( name.StartsWith( "g_t", StringComparison.Ordinal ) ) name = name[3..];

		if ( Lookup( name ) is { } role ) return (role, null);

		// Layered shaders suffix each layer's textures with A, B, C, D.
		if ( name.Length > 1 && name[^1] is >= 'A' and <= 'D' && Lookup( name[..^1] ) is { } layered ) return (layered, name[^1]);

		return (MaterialTextureRole.Unknown, null);

		static MaterialTextureRole? Lookup( string name )
		{
			foreach ( var (n, r) in RoleNames )
				if ( string.Equals( n, name, StringComparison.OrdinalIgnoreCase ) ) return r;
			return null;
		}
	}

	public static string ShaderSourcePath( string shader )
	{
		var path = AssetPath.Normalize( shader );
		if ( path.Length == 0 ) return path;
		if ( AssetPath.Extension( path ) == "vfx" ) path = AssetPath.ChangeExtension( path, "shader" );
		if ( !path.Contains( '/' ) ) path = $"shaders/{path}";
		return path;
	}
}

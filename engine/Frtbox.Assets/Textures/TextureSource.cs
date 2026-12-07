using System.Text.Json;
using System.Text.Json.Nodes;
using Frtbox.Assets.KeyValues;

namespace Frtbox.Assets.Textures;

public enum TextureSourceFormat
{
	Json,
	EmbeddedResource,
	Dmx,
}

public sealed record TextureInput( string Path, string Name, string ColorSpace, string Type );

public sealed record TextureSequence( string Source, bool IsLooping, bool FlipBook, int Columns, int Rows, int Frames, int StartFrame );

public sealed class TextureSource : SourceAsset
{
	public TextureSourceFormat Format { get; init; }

	public List<TextureInput> Inputs { get; } = [];
	public List<TextureSequence> Sequences { get; } = [];

	public string OutputType { get; internal set; } = "2D";
	public string OutputFormat { get; internal set; } = "";
	public string InputColorSpace { get; internal set; } = "";
	public string OutputColorSpace { get; internal set; } = "";
	public string MipAlgorithm { get; internal set; } = "";
	public int MinDimension { get; internal set; }
	public int MaxDimension { get; internal set; }

	public string Generator { get; internal set; } = "";
	public JsonObject? GeneratorData { get; internal set; }

	public bool IsCubemap => OutputType.Equals( "CUBE", StringComparison.OrdinalIgnoreCase );
}

public static class TextureReader
{
	public static TextureSource ReadFile( string fullPath, string? sourcePath = null ) => Parse( SourceText.Read( fullPath ), sourcePath ?? fullPath );

	public static TextureSource Parse( string text, string sourcePath )
	{
		if ( DmxTextReader.IsDmx( text ) ) return ParseDmx( text, sourcePath );
		return ParseJson( text, sourcePath );
	}

	static TextureSource ParseJson( string text, string sourcePath )
	{
		JsonObject? root;
		try
		{
			root = JsonNode.Parse( text.TrimStart( TextLayout.ByteOrderMark ), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = Resources.ResourceReader.JsonMaxDepth } ) as JsonObject;
		}
		catch ( JsonException e )
		{
			var failed = new TextureSource { SourcePath = sourcePath, Format = TextureSourceFormat.Json };
			failed.Report( AssetDiagnosticSeverity.Error, "parse-error", e.Message );
			return failed;
		}

		if ( root is null )
		{
			var failed = new TextureSource { SourcePath = sourcePath, Format = TextureSourceFormat.Json };
			failed.Report( AssetDiagnosticSeverity.Error, "parse-error", "The file isn't a JSON object" );
			return failed;
		}

		if ( root.ContainsKey( "$compiler" ) ) return ReadEmbedded( root, sourcePath );

		var texture = new TextureSource { SourcePath = sourcePath, Format = TextureSourceFormat.Json };
		texture.InputColorSpace = String( root, "InputColorSpace" );
		texture.OutputColorSpace = String( root, "OutputColorSpace" );
		texture.OutputFormat = String( root, "OutputFormat" );
		texture.MipAlgorithm = String( root, "OutputMipAlgorithm" );
		texture.OutputType = String( root, "OutputTypeString" ) is { Length: > 0 } type ? type : "2D";

		if ( root["Images"] is JsonArray images )
		{
			foreach ( var image in images )
			{
				if ( image?.GetValueKind() != JsonValueKind.String ) continue;
				var path = image.GetValue<string>();
				texture.Inputs.Add( new TextureInput( path, "", texture.InputColorSpace, "" ) );
				texture.Reference( path, AssetReferenceKind.Texture, "Images", relativeToSource: true );
			}
		}

		if ( root["Sequences"] is JsonArray sequences )
		{
			foreach ( var item in sequences.OfType<JsonObject>() )
			{
				var source = String( item, "Source" );
				texture.Sequences.Add( new TextureSequence( source, Bool( item, "IsLooping" ), Bool( item, "FlipBook" ), Int( item, "Columns" ), Int( item, "Rows" ), Int( item, "Frames", 64 ), Int( item, "StartFrame" ) ) );
				if ( source.Length > 0 )
				{
					texture.Inputs.Add( new TextureInput( source, "", texture.InputColorSpace, "" ) );
					texture.Reference( source, AssetReferenceKind.Texture, "Sequences", relativeToSource: true );
				}
			}
		}

		if ( texture.Inputs.Count == 0 ) texture.Report( AssetDiagnosticSeverity.Warning, "no-inputs", "The texture names no images" );
		return texture;
	}

	static TextureSource ReadEmbedded( JsonObject root, string sourcePath )
	{
		var texture = new TextureSource { SourcePath = sourcePath, Format = TextureSourceFormat.EmbeddedResource };
		texture.Generator = String( root, "$source" );
		texture.GeneratorData = root["data"] as JsonObject;

		if ( String( root, "$compiler" ) != "texture" )
			texture.Report( AssetDiagnosticSeverity.Warning, "not-a-texture", $"Embedded resource compiler is '{String( root, "$compiler" )}', not 'texture'" );

		if ( texture.GeneratorData is { } data && String( data, "FilePath" ) is { Length: > 0 } file )
		{
			texture.Inputs.Add( new TextureInput( file, "", "", "" ) );
			texture.Reference( file, AssetReferenceKind.Texture, $"{texture.Generator} FilePath", relativeToSource: true );
		}

		return texture;
	}

	static TextureSource ParseDmx( string text, string sourcePath )
	{
		var texture = new TextureSource { SourcePath = sourcePath, Format = TextureSourceFormat.Dmx };
		DmxDocument document;
		try
		{
			document = DmxTextReader.Parse( text );
		}
		catch ( KVParseException e )
		{
			texture.Report( AssetDiagnosticSeverity.Error, "parse-error", e.Message );
			return texture;
		}

		var root = document.Elements.FirstOrDefault( x => x.GetString( "_class" ) == "CDmeVtex" );
		if ( root is null )
		{
			texture.Report( AssetDiagnosticSeverity.Error, "no-vtex", "No CDmeVtex element" );
			return texture;
		}

		texture.OutputType = root.GetString( "m_outputTypeString" ) is { Length: > 0 } type ? type : "2D";
		texture.OutputFormat = root.GetString( "m_outputFormat", "" );
		texture.MinDimension = (int)root.GetLong( "m_nOutputMinDimension" );
		texture.MaxDimension = (int)root.GetLong( "m_nOutputMaxDimension" );

		foreach ( var input in root.GetArray( "m_inputTextureArray" )?.OfType<KVObject>() ?? [] )
		{
			var path = input.GetString( "m_fileName", "" );
			texture.Inputs.Add( new TextureInput( path, input.GetString( "m_name", "" ), input.GetString( "m_colorSpace", "" ), input.GetString( "m_typeString", "" ) ) );
			texture.Reference( path, AssetReferenceKind.Texture, "m_inputTextureArray", relativeToSource: true );
		}

		if ( texture.Inputs.Count > 0 ) texture.InputColorSpace = texture.Inputs[0].ColorSpace;

		if ( root.GetArray( "m_textureOutputChannelArray" )?.OfType<KVObject>().FirstOrDefault() is { } channel )
		{
			texture.OutputColorSpace = channel.GetString( "m_outputColorSpace", "" );
			texture.MipAlgorithm = channel.GetObject( "m_mipAlgorithm" )?.GetString( "m_algorithm", "" ) ?? "";
		}

		return texture;
	}

	static string String( JsonObject obj, string key ) => obj[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

	static bool Bool( JsonObject obj, string key ) => obj[key] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

	static int Int( JsonObject obj, string key, int fallback = 0 ) => obj[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>( out var i ) ? i : fallback;
}

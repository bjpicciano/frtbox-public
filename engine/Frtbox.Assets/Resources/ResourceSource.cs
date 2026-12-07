using System.Text;
using System.Text.Json;
using Frtbox.Assets.KeyValues;
using Frtbox.Assets.Paths;

namespace Frtbox.Assets.Resources;

// Their settings belong to their own C# types (SoundEvent, Surface, DecalDefinition), so this only reads the files they name.
public sealed class ResourceSource : SourceAsset
{
	public Kv3Document? Kv3 { get; init; }
}

public static class ResourceReader
{
	// The engine's limit for resource JSON: scenes nest one level per GameObject, so the default of 64 rejects real scenes.
	public const int JsonMaxDepth = 512;

	public static ResourceSource ReadFile( string fullPath, string? sourcePath = null, Func<string, bool>? resourceExtension = null )
	{
		var (text, stamp) = FileStamp.Read( fullPath );
		var resource = Parse( text, sourcePath ?? fullPath, resourceExtension );
		if ( resource.Kv3 is { } document ) document.Stamp = stamp;
		return resource;
	}

	public static ResourceSource Parse( string text, string sourcePath, Func<string, bool>? resourceExtension = null )
	{
		bool IsPath( string value ) => AssetPath.LooksLikeResourcePath( value )
			|| (resourceExtension is not null && AssetPath.LooksLikePath( value ) && resourceExtension( AssetPath.Extension( value.Trim() ) ));

		if ( Kv3Reader.HasHeader( text ) )
		{
			try
			{
				var document = Kv3Reader.Parse( text );
				var kv = new ResourceSource { SourcePath = sourcePath, Kv3 = document };
				ScanKv3( kv, document.Root, "", IsPath );
				return kv;
			}
			catch ( KVParseException e )
			{
				var failed = new ResourceSource { SourcePath = sourcePath };
				failed.Report( AssetDiagnosticSeverity.Error, "parse-error", e.Message );
				return failed;
			}
		}

		var resource = new ResourceSource { SourcePath = sourcePath };
		try
		{
			ScanJson( resource, Encoding.UTF8.GetBytes( text.TrimStart( TextLayout.ByteOrderMark ) ), IsPath );
		}
		catch ( JsonException e )
		{
			resource.References.Clear();
			resource.Report( AssetDiagnosticSeverity.Error, "parse-error", e.Message );
		}
		return resource;
	}

	public static AssetReferenceKind KindOf( string path )
	{
		var extension = AssetPath.Extension( AssetPath.StripCompiledSuffix( path ) );
		if ( AssetPath.IsImage( path ) || extension == "vtex" ) return AssetReferenceKind.Texture;
		if ( AssetPath.IsAudio( path ) ) return AssetReferenceKind.Sound;
		if ( AssetPath.IsMesh( path ) ) return AssetReferenceKind.Mesh;
		return extension switch
		{
			"vmat" => AssetReferenceKind.Material,
			"vmdl" => AssetReferenceKind.Model,
			"vmdl_prefab" => AssetReferenceKind.ModelPrefab,
			"vsnd" or "sound" or "vsndevts" or "sndscape" => AssetReferenceKind.Sound,
			"vpcf" => AssetReferenceKind.Particle,
			"surface" => AssetReferenceKind.Surface,
			"shader" or "shdrgrph" or "vfx" => AssetReferenceKind.Shader,
			"vanmgrph" => AssetReferenceKind.AnimationGraph,
			_ => AssetReferenceKind.Resource,
		};
	}

	// Streamed without building a tree: scenes run to megabytes.
	static void ScanJson( ResourceSource resource, byte[] utf8, Func<string, bool> isPath )
	{
		var reader = new Utf8JsonReader( utf8, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = JsonMaxDepth } );
		var embedded = new Stack<bool>();
		string property = "";
		while ( reader.Read() )
		{
			switch ( reader.TokenType )
			{
				case JsonTokenType.StartObject:
					embedded.Push( false );
					break;

				case JsonTokenType.EndObject:
					embedded.Pop();
					break;

				case JsonTokenType.PropertyName:
					property = reader.GetString() ?? "";
					if ( property == "$compiler" && embedded.Count > 0 )
					{
						embedded.Pop();
						embedded.Push( true );
					}

					// Package references ("facepunch.flatgrass") and component types ("Sandbox.Decal") aren't files, and an
					// embedded resource's "compiled" (written after its "$compiler") is where the engine caches its output.
					if ( property is "__references" or "__type" || (property == "compiled" && embedded.Count > 0 && embedded.Peek()) )
						reader.Skip();
					break;

				case JsonTokenType.String:
					// Most strings in a scene are names, numbers and GUIDs; only decode those with an extension.
					if ( !reader.HasValueSequence && reader.ValueSpan.IndexOf( (byte)'.' ) < 0 ) break;
					var text = reader.GetString();
					if ( text is not null && isPath( text ) ) resource.Reference( text, KindOf( text ), property );
					break;
			}
		}
	}

	static void ScanKv3( ResourceSource resource, KVValue value, string where, Func<string, bool> isPath )
	{
		switch ( value )
		{
			case KVObject obj:
				foreach ( var p in obj.Properties ) ScanKv3( resource, p.Value, where.Length == 0 ? p.Key : $"{where}.{p.Key}", isPath );
				break;

			case KVArray array:
				foreach ( var item in array ) ScanKv3( resource, item, where, isPath );
				break;

			case KVString s when s.Value.Length > 0 && (s.Flags?.Contains( "resource", StringComparison.Ordinal ) == true || isPath( s.Value )):
				resource.Reference( s.Value, KindOf( s.Value ), where );
				break;
		}
	}
}

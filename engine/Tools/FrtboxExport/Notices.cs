using System.Text.Json;
using System.Text.Json.Nodes;

namespace Frtbox.Export;

static class Notices
{
	public const string Folder = "bin/thirdpartylegalnotices";

	public static JsonObject Place( string folder, string engine )
	{
		var source = Path.Combine( engine, "thirdpartylegalnotices" );
		var indexFile = Path.Combine( source, "dependency_index.json" );
		if ( !File.Exists( indexFile ) ) throw new FileNotFoundException( $"No licence notices at {source}" );

		var target = Path.Combine( folder, Folder );
		if ( Directory.Exists( target ) ) Directory.Delete( target, true );
		Directory.CreateDirectory( Path.Combine( target, "licenses" ) );

		var files = Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories )
			.Select( f => Path.GetRelativePath( folder, f ).Replace( '\\', '/' ) )
			.Where( f => !f.StartsWith( Folder + "/", StringComparison.Ordinal ) )
			.ToList();

		var index = JsonNode.Parse( File.ReadAllText( indexFile ), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true } )!.AsObject();
		var shipped = new JsonArray();
		var names = new List<string>();
		foreach ( var component in index["Components"]!.AsArray().Select( c => c!.AsObject() ) )
		{
			var globs = component["Ships"]?.AsArray().Select( g => new Frtbox.Audit.Glob( g!.GetValue<string>() ) ).ToList() ?? [];
			if ( !globs.Any( g => files.Any( g.IsMatch ) ) ) continue;

			var name = component["Name"]!.GetValue<string>();
			var slug = component["LicenseFile"]?.GetValue<string>() ?? name.ToLowerInvariant().Replace( ' ', '-' );
			var text = Path.Combine( source, "licenses", slug );
			if ( Directory.Exists( text ) ) CopyFolder( text, Path.Combine( target, "licenses", slug ) );
			else if ( File.Exists( text ) ) File.Copy( text, Path.Combine( target, "licenses", slug ), true );
			else throw new FileNotFoundException( $"{name} ships, but its licence text {text} is missing" );

			var entry = component.DeepClone().AsObject();
			entry.Remove( "Ships" );
			shipped.Add( entry );
			names.Add( name );
		}

		var written = new JsonObject { ["Components"] = shipped };
		File.WriteAllText( Path.Combine( target, "dependency_index.json" ), written.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );

		// A checkout keeps it at the repo root, above game/
		var license = new[] { Path.Combine( engine, "LICENSE.md" ), Path.Combine( engine, "..", "LICENSE.md" ) }.FirstOrDefault( File.Exists )
			?? throw new FileNotFoundException( $"No LICENSE.md in {engine} or above it: an export has to carry the engine's licence" );
		File.Copy( license, Path.Combine( target, "LICENSE.md" ), true );

		Console.WriteLine( $"notices: {names.Count} components: {string.Join( ", ", names )}" );
		return new JsonObject { ["components"] = new JsonArray( names.Select( n => (JsonNode)n ).ToArray() ) };
	}

	static void CopyFolder( string from, string to )
	{
		foreach ( var file in Directory.EnumerateFiles( from, "*", SearchOption.AllDirectories ) )
		{
			var target = Path.Combine( to, Path.GetRelativePath( from, file ) );
			Directory.CreateDirectory( Path.GetDirectoryName( target )! );
			File.Copy( file, target, true );
		}
	}
}

using System;
using System.IO;

namespace Editor;

public partial class ProjectPublisher
{
	public partial class PackageManifest
	{
		public static PackageManifest ForStandaloneExport() => new() { IncludeSourceFiles = true, IncludeShippedContent = true };

		public List<string> ShaderFailures { get; } = [];

		// A source's binary data (name_d) and its scene's bakes (name_scene_data/), which upstream ships inside or beside the compiled files an export of sources doesn't have
		async Task AddBinaryData( Asset asset )
		{
			foreach ( var (absolute, relative) in CompanionFiles( asset.GetSourceFile( true ), asset.GetSourceFile( false ) ) )
				await AddFile( absolute, relative );
		}

		internal static IEnumerable<(string Absolute, string Relative)> CompanionFiles( string sourceAbsolute, string sourceRelative )
		{
			if ( string.IsNullOrEmpty( sourceAbsolute ) || string.IsNullOrEmpty( sourceRelative ) ) yield break;
			if ( System.IO.File.Exists( sourceAbsolute + "_d" ) ) yield return (sourceAbsolute + "_d", sourceRelative + "_d");

			var folder = Path.ChangeExtension( sourceAbsolute, null ) + "_scene_data";
			if ( Directory.Exists( folder ) )
			{
				var relativeFolder = Path.ChangeExtension( sourceRelative, null ) + "_scene_data";
				foreach ( var file in Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ) )
				{
					var relative = (relativeFolder + "/" + Path.GetRelativePath( folder, file )).Replace( '\\', '/' );
					if ( ResourceFileAllowed( relative ) ) yield return (file, relative);
				}
			}

			// A bake the source names in another's folder (a scene saved under a new name keeps its navmesh path)
			foreach ( var (file, relative) in NamedBakeFiles( sourceAbsolute, sourceRelative ) )
				yield return (file, relative);
		}

		static IEnumerable<(string Absolute, string Relative)> NamedBakeFiles( string sourceAbsolute, string sourceRelative )
		{
			var normalized = sourceAbsolute.Replace( '\\', '/' );
			var relativeSource = sourceRelative.Replace( '\\', '/' ).TrimStart( '/' );
			if ( !normalized.EndsWith( relativeSource, StringComparison.OrdinalIgnoreCase ) || !File.Exists( sourceAbsolute ) || new FileInfo( sourceAbsolute ).Length > 256 << 20 ) yield break;
			var root = normalized[..^relativeSource.Length];
			string text;
			try { text = File.ReadAllText( sourceAbsolute ); }
			catch ( IOException ) { yield break; }
			foreach ( System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches( text, "\"([^\"\\r\\n:]*_scene_data/[^\"\\r\\n:]+)\"" ) )
			{
				var relative = match.Groups[1].Value.Replace( '\\', '/' ).TrimStart( '/' );
				if ( relative.Split( '/' ).Contains( ".." ) || !ResourceFileAllowed( relative ) ) continue;
				var file = Path.Combine( root, relative );
				if ( !File.Exists( file ) ) continue;
				yield return (Path.GetFullPath( file ), relative);

				// And the images a texture names (a bake's .dds), beside it or from the root
				if ( !relative.EndsWith( ".vtex", StringComparison.OrdinalIgnoreCase ) ) continue;
				foreach ( var image in TextureImages( file ) )
				{
					var folder = Path.GetDirectoryName( relative )?.Replace( '\\', '/' );
					foreach ( var named in new[] { string.IsNullOrEmpty( folder ) ? image : $"{folder}/{image}", image } )
					{
						if ( named.Split( '/' ).Contains( ".." ) || !ResourceFileAllowed( named ) || !File.Exists( Path.Combine( root, named ) ) ) continue;
						yield return (Path.GetFullPath( Path.Combine( root, named ) ), named);
						break;
					}
				}
			}
		}

		static IEnumerable<string> TextureImages( string vtex )
		{
			System.Text.Json.Nodes.JsonNode node;
			try { node = System.Text.Json.Nodes.JsonNode.Parse( File.ReadAllText( vtex ) ); }
			catch ( Exception e ) when ( e is IOException or System.Text.Json.JsonException ) { yield break; }
			if ( node?["Images"] is not System.Text.Json.Nodes.JsonArray images ) yield break;
			foreach ( var image in images )
			{
				if ( image?.GetValueKind() == System.Text.Json.JsonValueKind.String && image.GetValue<string>() is { Length: > 0 } name && !name.Contains( ':' ) )
					yield return name.Replace( '\\', '/' ).TrimStart( '/' );
			}
		}
	}
}

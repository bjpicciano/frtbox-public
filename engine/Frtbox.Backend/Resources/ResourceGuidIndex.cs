using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Frtbox.Backend.Resources;

// The .meta GUID index: each root's own, kept beside the game, and an export's baked one, which frtbox-export writes into imported/ by path relative to the game folder so the export can be moved
public static class ResourceGuidIndex
{
	public const string BakedFile = "resourceguids.bin";

	const int Format = 1;

	internal static string BakedPath( string gameFolder ) => Path.Combine( gameFolder, "imported", BakedFile );

	// Every .meta in an exported game but its binaries, its import cache and its engine state
	public static int WriteBaked( string gameFolder )
	{
		string[] skipped = ["bin", "imported", ".source2"];
		var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
		var metas = Directory.EnumerateFiles( gameFolder, "*.meta", new EnumerationOptions { IgnoreInaccessible = true } )
			.Concat( Directory.EnumerateDirectories( gameFolder ).Where( d => !skipped.Contains( Path.GetFileName( d ), StringComparer.OrdinalIgnoreCase ) ).SelectMany( d => Directory.EnumerateFiles( d, "*.meta", options ) ) )
			.Order( StringComparer.Ordinal ).ToArray();

		var entries = new (string Path, long Length, long Ticks, Guid? Guid)[metas.Length];
		Parallel.For( 0, metas.Length, i =>
		{
			var info = new FileInfo( metas[i] );
			entries[i] = (Path.GetRelativePath( gameFolder, metas[i] ).Replace( '\\', '/' ), info.Length, info.LastWriteTimeUtc.Ticks, MetaGuid( metas[i] ));
		} );

		Write( BakedPath( gameFolder ), entries );
		return entries.Length;
	}

	internal static Dictionary<string, (long Length, long Ticks, Guid? Guid)> Read( string file )
	{
		var known = new Dictionary<string, (long, long, Guid?)>( StringComparer.OrdinalIgnoreCase );
		try
		{
			using var reader = new BinaryReader( File.OpenRead( file ) );
			if ( reader.ReadInt32() != Format ) return known;
			for ( int n = reader.ReadInt32(), i = 0; i < n; i++ )
			{
				var path = reader.ReadString();
				var length = reader.ReadInt64();
				var ticks = reader.ReadInt64();
				Guid? guid = reader.ReadBoolean() ? new Guid( reader.ReadBytes( 16 ) ) : null;
				known[path] = (length, ticks, guid);
			}
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or EndOfStreamException or ArgumentException )
		{
			known.Clear();
		}

		return known;
	}

	// Written aside and moved over, so a reader never sees half an index
	internal static void Write( string file, IReadOnlyCollection<(string Path, long Length, long Ticks, Guid? Guid)> entries )
	{
		Directory.CreateDirectory( Path.GetDirectoryName( file ) );
		var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
		using ( var writer = new BinaryWriter( File.Create( temporary ) ) )
		{
			writer.Write( Format );
			writer.Write( entries.Count );
			foreach ( var (path, length, ticks, guid) in entries )
			{
				writer.Write( path );
				writer.Write( length );
				writer.Write( ticks );
				writer.Write( guid.HasValue );
				if ( guid is { } g ) writer.Write( g.ToByteArray() );
			}
		}

		File.Move( temporary, file, overwrite: true );
	}

	internal static Guid? MetaGuid( string metaFile )
	{
		try
		{
			using var stream = new FileStream( metaFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete );
			using var doc = JsonDocument.Parse( stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } );
			if ( doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty( "guid", out var value ) && value.ValueKind == JsonValueKind.String && Guid.TryParse( value.GetString(), out var guid ) && guid != Guid.Empty )
				return guid;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or JsonException ) { }

		return null;
	}
}

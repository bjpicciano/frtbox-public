#nullable enable

using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

// Only a folder an editor named and a claim records is deleted, and only for a project under the temporary folder, so a project a person opened keeps its cache.
public static class PipelineCaches
{
	static readonly string Claims = Path.Combine( Path.GetTempPath(), "frtbox-pipeline-claims" );

	public const string FolderScript = """
		var device = typeof( Sandbox.Graphics ).GetProperty( "BorealisVulkanDevice", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic )?.GetValue( null );
		var file = device?.GetType().GetProperty( "PipelineCachePath" )?.GetValue( device ) as string;
		return string.IsNullOrEmpty( file ) ? "" : System.IO.Path.GetDirectoryName( file );
		""";

	public static void Claim( string project, string? folder )
	{
		Sweep();
		var full = Path.GetFullPath( project );
		if ( string.IsNullOrEmpty( folder ) || !IsCacheFolder( folder ) ) return;
		if ( !full.StartsWith( Path.GetFullPath( Path.GetTempPath() ), StringComparison.OrdinalIgnoreCase ) ) return;

		Directory.CreateDirectory( Claims );
		var id = Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( System.Text.Encoding.UTF8.GetBytes( folder.ToLowerInvariant() ) ) )[..32];
		File.WriteAllLines( Path.Combine( Claims, $"{id}.txt" ), [full, folder] );
	}

	public static void Sweep()
	{
		if ( !Directory.Exists( Claims ) ) return;
		foreach ( var claim in Directory.EnumerateFiles( Claims, "*.txt" ) )
		{
			try
			{
				var lines = File.ReadAllLines( claim );
				if ( lines.Length < 2 || File.Exists( lines[0] ) || Directory.Exists( lines[0] ) ) continue;
				if ( IsCacheFolder( lines[1] ) && Directory.Exists( lines[1] ) ) Directory.Delete( lines[1], true );
				File.Delete( claim );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				// An editor still closing holds its cache file for a moment, and another process may be releasing the same claim: the next sweep takes it
			}
		}
	}

	// A claim file is no reason to delete anything but a pipeline cache folder
	static bool IsCacheFolder( string folder ) =>
		Path.IsPathFullyQualified( folder ) && string.Equals( Path.GetFileName( Path.GetDirectoryName( folder ) ), "borealispipelines", StringComparison.OrdinalIgnoreCase );
}

[TestClass]
public sealed class PipelineCachesAfterRun
{
	[AssemblyCleanup]
	public static void Sweep() => PipelineCaches.Sweep();
}

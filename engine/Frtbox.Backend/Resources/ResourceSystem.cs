using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Frtbox.Assets.Paths;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Resources;

internal sealed class ResourceManifest( string path, ResourceKind? kind ) : NativeObject, IHResourceManifest
{
	public string Path { get; } = path;

	public ResourceKind? Kind { get; } = kind;

	public bool IsLoaded => Kind is not { } k || ResourceLibrary.IsReady( k, Path );
}

internal sealed partial class ResourceSystem : Ig_pResourceSystemStatic
{
	static volatile bool shuttingDown;

	static readonly Lazy<HashSet<string>> nativeTypes = new( ReadNativeTypes );

	internal static void Install()
	{
		Core.Engine.ShuttingDown += () => shuttingDown = true;
	}

	static HashSet<string> ReadNativeTypes()
	{
		var types = new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { "vmdl", "vmat", "vtex", "shader", "vanmgrph", "vphys", "vsnd", "vpcf", "vmap" };
		var file = Path.Combine( Core.Platform.GameFolder, "bin", "assettypes.txt" );
		try
		{
			if ( File.Exists( file ) )
				foreach ( Match m in AssetTypeExtension().Matches( File.ReadAllText( file ) ) ) types.Add( m.Groups[1].Value );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException ) { }
		return types;
	}

	[GeneratedRegex( @"\bextension\s*=\s*""(\w+)""" )]
	private static partial Regex AssetTypeExtension();

	public static bool IsNativeType( string name ) => !string.IsNullOrEmpty( name ) && nativeTypes.Value.Contains( AssetPath.Extension( AssetPath.StripCompiledSuffix( name ) ) );

	void Ig_pResourceSystemStatic.ReloadSymlinkedResidentResources() { }

	void Ig_pResourceSystemStatic.UpdateSimple() => ResourceReloads.Apply();

	bool Ig_pResourceSystemStatic.HandlesResource( string name ) => IsNativeType( name );

	bool Ig_pResourceSystemStatic.HasPendingWork() => ResourceLibrary.Pending > 0;

	int Ig_pResourceSystemStatic.GetNumPendingStreamingRequests() => 0;

	bool Ig_pResourceSystemStatic.IsShuttingDown() => shuttingDown;

	void Ig_pResourceSystemStatic.InvalidateDatabase()
	{
		ResourceRoots.FilesChanged();
		ResourceGuids.Rebuild();
	}

	void Ig_pResourceSystemStatic.NotifyMetaFileChanged( string resourcePath, bool fileExists ) => ResourceGuids.Changed( resourcePath, fileExists );

	IHResourceManifest Ig_pResourceSystemStatic.LoadResourceInManifest( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) ) return null;
		var path = ResourceLibrary.Normalize( name );
		var kind = ResourceLibrary.KindOf( path );
		if ( kind is { } k ) ResourceLibrary.Prefetch( k, path );
		return new ResourceManifest( path, kind );
	}

	void Ig_pResourceSystemStatic.ReloadResource( string name ) => ResourceReloads.Reload( name );

	void Ig_pResourceSystemStatic.DestroyResourceManifest( IHResourceManifest manifest ) => (manifest as ResourceManifest)?.Free();

	bool Ig_pResourceSystemStatic.IsManifestLoaded( IHResourceManifest manifest ) => manifest is not ResourceManifest m || m.IsLoaded;

	void Ig_pResourceSystemStatic.GetAllCodeManifests( ICUtlVectorString values ) { }

	bool Ig_pResourceSystemStatic.ResolvePathToGuid( string path, out Guid guid ) => ResourceGuids.TryGetGuid( path, out guid );

	string Ig_pResourceSystemStatic.ResolveGuidToPath( Guid guid ) => ResourceGuids.PathOf( guid ) ?? "";

	bool Ig_pResourceSystemStatic.NeedsGuidWrite( string path ) => ResourceGuids.TakeUnwritten( path );
}

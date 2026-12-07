using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Frtbox.Backend.Tools.Bindings.AssetSystem;

namespace Frtbox.Backend.Tools.AssetSystem;

// Assets load from source (hard rule: no compiled _c file is read or written), so an asset has no file in the game location.
internal sealed class AssetFile : NativeObject, IIAsset
{
	public uint Index { get; init; }
	public AssetTypeInfo Type { get; init; }
	public AssetDatabase.Root Root { get; set; }

	public string RelativePath { get; set; }

	public string AbsolutePath => Path.Combine( Root.FullPath, RelativePath.Replace( '/', Path.DirectorySeparatorChar ) );

	// An asset is never destroyed while the editor runs.
	public bool Deleted { get; set; }

	public Guid Guid => Frtbox.Backend.Resources.ResourceGuids.TryGetGuid( RelativePath, out var guid ) ? guid : FallbackGuid;

	public Guid FallbackGuid { get; init; }

	internal AssetReferences References { get; set; }

	// The bulk add that last found it on disk (AssetDatabase.Listing)
	internal int Listed { get; set; }

	public bool SourceExists => !Deleted && ((Listed != 0 && Listed == AssetDatabase.Listing) || File.Exists( AbsolutePath ));

	string IIAsset.GetFriendlyName_Transient() => Path.GetFileNameWithoutExtension( RelativePath );

	string IIAsset.GetRelativePath_Transient( AssetLocation_t source ) => source == AssetLocation_t.Game || Deleted ? "" : RelativePath;

	string IIAsset.GetAbsolutePath_Transient( AssetLocation_t source ) => source == AssetLocation_t.Game || !SourceExists ? "" : AbsolutePath;

	Guid IIAsset.GetGuid() => Guid;
	bool IIAsset.HasAnyFiles() => SourceExists;
	bool IIAsset.IsCached() => true;
	bool IIAsset.CanReload() => Type.IsResource;

	// Compiling is a no-op that succeeds (see AssetDatabase.Compile); a simple file has nothing to compile
	bool IIAsset.CanRecompile() => Type.IsResource && !Type.IsUncompiled;

	uint IIAsset.GetAssetIndexInt() => Index;

	// No native tool opens assets (ModelDoc, Hammer and the material editor aren't available). Upstream reports the unavailable tool before asking for a model only, so a material or a map gets the same notice here.
	bool IIAsset.OpenInTool()
	{
		var tool = Type?.Extension.ToLowerInvariant() switch { "vmat" => "met", "vmap" => "hammer", _ => null };
		if ( tool is not null ) global::Editor.EngineTools.EnsureAvailable( tool );
		return false;
	}

	bool IIAsset.OpenInSecondaryTool( string tool ) => false;

	void IIAsset.GetAssetsIDependOn( ICUtlVectorAsset list, bool deep ) => Fill( list, AssetDatabase.References( this, deep ) );
	void IIAsset.GetAssetsIReference( ICUtlVectorAsset list, bool deep ) => Fill( list, AssetDatabase.References( this, deep ) );
	void IIAsset.GetAssetsDependingOnMe( ICUtlVectorAsset list, bool deep ) => Fill( list, AssetDatabase.Referencing( this, deep ) );
	void IIAsset.GetAssetsReferencingMe( ICUtlVectorAsset list, bool deep ) => Fill( list, AssetDatabase.Referencing( this, deep ) );

	// Child assets are what a compile generates (textures a material makes); nothing generates any here
	void IIAsset.GetAssetsIParent( ICUtlVectorAsset list, bool deep ) { }
	void IIAsset.GetAssetsParentingMe( ICUtlVectorAsset list, bool deep ) { }

	static void Fill( ICUtlVectorAsset list, IEnumerable<AssetFile> assets )
	{
		if ( list is AssetList l ) l.Items.AddRange( assets );
	}

	IReadOnlyList<string> InputFiles => References?.InputFiles ?? [];

	int IIAsset.AdditionalRelatedFileCount() => InputFiles.Count;
	int IIAsset.AdditionalInputDependencyCount() => InputFiles.Count;
	string IIAsset.GetAdditionalRelatedFile_Transient( int nIndex ) => Item( InputFiles, nIndex );
	string IIAsset.GetAdditionalRelatedFileRelativePath_Transient( int nIndex ) => AssetDatabase.RelativeToRoot( Item( InputFiles, nIndex ) );
	string IIAsset.GetAdditionalInputDependency_Transient( int nIndex ) => Item( InputFiles, nIndex );
	AssetLocation_t IIAsset.GetAdditionalRelatedFileLocation( int nIndex ) => AssetLocation_t.Content;

	static string Item( IReadOnlyList<string> list, int i ) => i >= 0 && i < list.Count ? list[i] : "";

	void IIAsset.GetUnrecognizedRelatedPaths( AssetRelatedPathType_t filterType, global::Frtbox.Backend.Bindings.ICUtlVectorString paths )
	{
		if ( paths is not Core.UtlVectorString list || References is null ) return;
		if ( filterType is not (AssetRelatedPathType_t.Reference or AssetRelatedPathType_t.Unknown) ) return;
		lock ( list.Items ) list.Items.AddRange( References.Unresolved );
	}

	void IIAsset.RequireDependencyInfo_Virtual() => AssetDatabase.EnsureReferences( this );
	bool IIAsset.NeedAnyDependencyUpdate_Virtual() => References is null && Type.IsResource;
	bool IIAsset.IsSourceUnchangedSinceCompile() => true;
	bool IIAsset.IsTrivialChildAsset() => false;
	bool IIAsset.HasHiddenAssetFlag() => false;
	int IIAsset.GetAssetTypeId() => Type.Index;

	void IIAsset.CacheAsset( bool bIsBlocking ) { }
	void IIAsset.UncacheAsset() { }

	bool IIAsset.HasSourceFile() => SourceExists;
	bool IIAsset.HasCompiledFile() => false;
	bool IIAsset.IsCompiled() => Type.IsResource && SourceExists;
	bool IIAsset.IsCompiledAndUpToDate() => Type.IsResource && SourceExists;
	bool IIAsset.IsCompileFailed() => false;

	// Edit info is what a compile records in the resource (a model's mesh count); there is none without one
	int IIAsset.FindIntEditInfo( string name ) => 0;
	string IIAsset.FindStringEditInfo( string name ) => "";

	string IIAsset.GetCompileStateReason_Transient() => SourceExists ? "loaded from its source file" : "its source file is missing";

	// Only the material loader reads text given in place of its file (a tool's unsaved edit), so other types refuse it.
	bool IIAsset.SetInMemoryReplacement( string data )
	{
		var refused = !SourceExists || data is null || !RelativePath.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase );
		Frtbox.Backend.Resources.ResourceReloads.Replace( AbsolutePath, refused ? null : data );
		return !refused;
	}

	void IIAsset.DiscardInMemoryReplacement() => Frtbox.Backend.Resources.ResourceReloads.Replace( AbsolutePath, null );

	public override string ToString() => $"{Root?.Name}:{RelativePath}";
}

internal sealed class AssetList : NativeObject, ICUtlVectorAsset
{
	public readonly List<AssetFile> Items = [];

	int ICUtlVectorAsset.Count() => Items.Count;
	IIAsset ICUtlVectorAsset.Element( int i ) => i >= 0 && i < Items.Count ? Items[i] : null;
	void ICUtlVectorAsset.DeleteThis() { }

	sealed class Factory : ICUtlVectorAssetStatic
	{
		ICUtlVectorAsset ICUtlVectorAssetStatic.Create( int growsize, int initialcapacity ) => new AssetList();
	}
}

// Nothing native opens an asset picker here, so it is only ever empty.
internal sealed class AssetTypeList : NativeObject, ICUtlVectorAssetType
{
	public readonly List<AssetTypeInfo> Items = [];

	int ICUtlVectorAssetType.Count() => Items.Count;
	IIAssetType ICUtlVectorAssetType.Element( int i ) => i >= 0 && i < Items.Count ? Items[i] : null;
	void ICUtlVectorAssetType.DeleteThis() { }

	sealed class Factory : ICUtlVectorAssetTypeStatic
	{
		ICUtlVectorAssetType ICUtlVectorAssetTypeStatic.Create( int growsize, int initialcapacity ) => new AssetTypeList();
	}
}

// With no native tools there are no native picker listeners, so the picked assets are only held.
internal sealed class AssetPickedWrapper : NativeObject, IAssetPickedWrapper
{
	public readonly List<IIAsset> Assets = [];

	void IAssetPickedWrapper.AddAsset( IIAsset asset )
	{
		if ( asset is not null ) Assets.Add( asset );
	}

	void IAssetPickedWrapper.DeleteThis() { }

	sealed class Factory : IAssetPickedWrapperStatic
	{
		IAssetPickedWrapper IAssetPickedWrapperStatic.Create() => new AssetPickedWrapper();
	}
}

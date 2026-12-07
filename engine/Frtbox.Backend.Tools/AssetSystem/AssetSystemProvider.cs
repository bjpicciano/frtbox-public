using System;
using System.Collections.Generic;
using Frtbox.Backend.Tools.Bindings.AssetSystem;
using Calls = Frtbox.Backend.Tools.Bindings.AssetSystem.ManagedCall;

namespace Frtbox.Backend.Tools.AssetSystem;

internal sealed class AssetSystemProvider : IIAssetSystemStatic
{
	public static Func<string, bool, bool> CompileHook { get; set; }

	static readonly Dictionary<string, int> builtAt = new( StringComparer.OrdinalIgnoreCase );
	static bool onDemandCompilesSuspended;

	void IIAssetSystemStatic.RecordAssetOpen( IIAsset pAsset )
	{
		if ( pAsset is AssetFile asset ) Calls.AssetSystem.RecordAssetOpen( asset.Index );
	}

	void IIAssetSystemStatic.RecordAssetOpen( string pAssetFileName )
	{
		if ( AssetDatabase.Find( pAssetFileName ) is { } asset ) Calls.AssetSystem.RecordAssetOpen( asset.Index );
	}

	IIAsset IIAssetSystemStatic.FindAssetByFilename( string pFilename ) => Live( AssetDatabase.Find( pFilename ) );
	IIAsset IIAssetSystemStatic.FindAssetByAssetRelativePath( string pFilename ) => Live( AssetDatabase.FindRelative( pFilename ) );
	IIAsset IIAssetSystemStatic.RegisterAssetFile( string pFilename ) => AssetDatabase.Register( pFilename );

	static AssetFile Live( AssetFile asset ) => asset is { Deleted: false } ? asset : null;

	void IIAssetSystemStatic.RunFrame() => AssetDatabase.RunFrame();
	void IIAssetSystemStatic.UpdateMods() => AssetDatabase.UpdateMods();
	int IIAssetSystemStatic.GetAllModsCount() => AssetDatabase.RootCount;

	bool IIAssetSystemStatic.RecompileAsset( IIAsset asset, bool full )
	{
		if ( asset is not AssetFile file || !file.SourceExists ) return false;
		return CompileHook?.Invoke( file.AbsolutePath, full ) ?? true;
	}

	void IIAssetSystemStatic.UpdateGameResourceType( string title, string extension, bool uncompiled ) => AssetDatabase.AddGameResourceType( title, extension, uncompiled );

	void IIAssetSystemStatic.SuspendOnDemandCompiles( bool suspend ) => onDemandCompilesSuspended = suspend;

	// The content build's verdicts: kept, though every source is current here whatever it says
	void IIAssetSystemStatic.SetAssetBuiltAt( string path, int epoch )
	{
		if ( string.IsNullOrEmpty( path ) ) return;
		lock ( builtAt ) builtAt[path] = epoch;
	}

	int IIAssetSystemStatic.GetContentChangeEpoch() => AssetDatabase.ContentChangeEpoch;

	// Loading never waits for a compile: the resource system reads the source
	bool IIAssetSystemStatic.EnsureAssetCurrentForLoad( IIAsset asset ) => asset is AssetFile { Deleted: false };

	void IIAssetSystemStatic.RegisterBuildOutputs( string paths ) { }
	void IIAssetSystemStatic.SetContentRootLocks( string lockFiles ) { }

	// Working sets and the tag database were the native asset system's own saved state; managed code keeps tags itself
	void IIAssetSystemStatic.LoadWorkingSetsAndTags() { }

	internal static bool OnDemandCompilesSuspended => onDemandCompilesSuspended;
}

internal sealed class AssetPreviewSystemProvider : IIAssetPreviewSystemStatic
{
	bool IIAssetPreviewSystemStatic.RenderAssetThumbnail( IIAsset pAsset, IntPtr targetPixmap ) => false;
	void IIAssetPreviewSystemStatic.OnThumbnailGenerated( IIAsset asset, IntPtr renderedPixmap ) { }
	global::Frtbox.Backend.Bindings.IIModel IIAssetPreviewSystemStatic.GetModelForAsset( IIAsset pAsset ) => null;
}

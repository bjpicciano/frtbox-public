using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Frtbox.Assets.KeyValues;
using Frtbox.Backend.Tools.Bindings.AssetSystem;

namespace Frtbox.Backend.Tools.AssetSystem;

internal sealed class AssetTypeInfo : NativeObject, IIAssetType
{
	public int Index { get; init; }
	public string Name { get; init; } = "";
	public string FriendlyName { get; init; } = "";
	public string Extension { get; init; } = "";
	public string[] AdditionalExtensions { get; init; } = [];
	public string IconLarge { get; init; }
	public string IconSmall { get; init; }
	public string Color { get; init; } = "";
	public string Category { get; init; } = "";
	public bool Hidden { get; init; }
	public bool IgnoresCompiledState { get; init; }
	public bool ContentIsText { get; init; }

	public bool IsSimple { get; init; }

	public bool IsResource => !IsSimple;

	public bool PrefersIcon { get; init; }

	public bool IsGameResource { get; init; }

	public bool IsUncompiled { get; set; }

	public bool HasExtension( string extension ) =>
		string.Equals( Extension, extension, StringComparison.OrdinalIgnoreCase ) || AdditionalExtensions.Any( x => string.Equals( x, extension, StringComparison.OrdinalIgnoreCase ) );

	string IIAssetType.GetFriendlyName() => FriendlyName;
	string IIAssetType.GetIconLg() => IconLarge;
	string IIAssetType.GetIconSm() => IconSmall;
	string IIAssetType.GetPrimaryExtension() => Extension;
	string IIAssetType.GetColor() => Color;
	string IIAssetType.GetCategory() => Category;
	bool IIAssetType.HideTypeByDefault() => Hidden;
	bool IIAssetType.IgnoreCompiledState() => IgnoresCompiledState;
	bool IIAssetType.IsContentFileText() => ContentIsText;
	bool IIAssetType.IsSimpleAsset() => IsSimple;

	bool IIAssetType.HasDependencies() => IsResource;

	bool IIAssetType.PrefersIconForThumbnail() => PrefersIcon;
	string IIAssetType.GetAssetTypeName() => Name;

	void IIAssetType.GetAdditionalExtensions( global::Frtbox.Backend.Bindings.ICUtlVectorString pExts )
	{
		if ( pExts is not Core.UtlVectorString list ) return;
		lock ( list.Items ) list.Items.AddRange( AdditionalExtensions );
	}

	public override string ToString() => $"{FriendlyName} (.{Extension})";
}

// The index is the type id managed code keys them by.
internal static class AssetTypes
{
	static readonly object sync = new();
	static readonly List<AssetTypeInfo> all = [];
	static readonly Dictionary<string, AssetTypeInfo> byExtension = new( StringComparer.OrdinalIgnoreCase );

	public static IReadOnlyList<AssetTypeInfo> All
	{
		get { lock ( sync ) return [.. all]; }
	}

	public static AssetTypeInfo Get( int index )
	{
		lock ( sync ) return index >= 0 && index < all.Count ? all[index] : null;
	}

	public static AssetTypeInfo ForExtension( string extension )
	{
		extension = (extension ?? "").TrimStart( '.' );
		if ( extension.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) extension = extension[..^2];
		lock ( sync ) return byExtension.TryGetValue( extension, out var t ) ? t : null;
	}

	public static AssetTypeInfo ForPath( string path ) => ForExtension( Path.GetExtension( path ) );

	public static void LoadEngineTypes( string assetTypesFile )
	{
		lock ( sync )
		{
			if ( all.Count > 0 ) return;
		}

		KVArray types;
		try
		{
			types = Kv3Reader.Parse( File.ReadAllText( assetTypesFile ) ).Root.AsObject()?["types"]?.AsArray();
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or KVParseException )
		{
			Runtime.Log( $"asset types: couldn't read {assetTypesFile}: {e.Message}" );
			return;
		}

		foreach ( var entry in types ?? (IEnumerable<KVValue>)[] )
		{
			if ( entry.AsObject() is not { } o ) continue;

			var ext = Str( o, "extension" );
			if ( string.IsNullOrEmpty( ext ) ) continue;

			Add( index => new AssetTypeInfo
			{
				Index = index,
				Name = $"{ext}_asset",
				FriendlyName = Str( o, "title" ) ?? ext,
				Extension = ext,
				AdditionalExtensions = o["extensions"]?.AsArray()?.Select( x => x.AsString() ).Where( x => !string.IsNullOrEmpty( x ) ).ToArray() ?? [],
				IconLarge = IconPath( Str( o, "icon" ), "lg" ),
				IconSmall = IconPath( Str( o, "icon" ), "sm" ),
				Color = Str( o, "color" ) ?? "",
				Category = Str( o, "category" ) ?? "",
				Hidden = Bool( o, "hidden" ),
				ContentIsText = Bool( o, "text" ),
				IsSimple = Bool( o, "simple" ),
			} );
		}
	}

	public static (AssetTypeInfo Type, bool Created) AddGameResource( string title, string extension, bool uncompiled )
	{
		extension = (extension ?? "").TrimStart( '.' );
		lock ( sync )
		{
			if ( byExtension.TryGetValue( extension, out var existing ) )
			{
				if ( existing.IsGameResource ) existing.IsUncompiled = uncompiled;
				return (existing, false);
			}
		}

		var type = Add( index => new AssetTypeInfo
		{
			Index = index,
			Name = $"{extension}_asset",
			FriendlyName = string.IsNullOrEmpty( title ) ? extension : title,
			Extension = extension,
			IconLarge = IconPath( null, "lg" ),
			IconSmall = IconPath( null, "sm" ),
			IsGameResource = true,
			IsUncompiled = uncompiled,
			ContentIsText = true,
		} );

		return (type, true);
	}

	static AssetTypeInfo Add( Func<int, AssetTypeInfo> create )
	{
		lock ( sync )
		{
			var type = create( all.Count );
			all.Add( type );
			byExtension.TryAdd( type.Extension, type );
			foreach ( var ext in type.AdditionalExtensions ) byExtension.TryAdd( ext, type );
			return type;
		}
	}

	static string IconPath( string icon, string size ) => $"assettypes/{(string.IsNullOrEmpty( icon ) ? "generic" : icon)}_{size}.png";

	static string Str( KVObject o, string key ) => o[key]?.AsString();
	static bool Bool( KVObject o, string key ) => o[key] is { } v && v.TryGetBool( out var b ) && b;
}

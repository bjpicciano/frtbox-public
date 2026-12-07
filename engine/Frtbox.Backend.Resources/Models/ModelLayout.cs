using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Import.Models;

namespace Frtbox.Backend.Resources;

internal sealed class ModelLayout
{
	public ulong[] MeshMasks { get; }
	public int[] MeshLods { get; }
	public List<string> MeshGroupNames { get; } = [];
	public ulong DefaultMask { get; }

	public List<ulong[]> PartChoiceMasks { get; } = [];

	public List<string> MaterialGroups { get; } = ["default"];

	public List<string[]> GroupMaterials { get; } = [];

	public int[][] SurfaceMaterial { get; }

	public ModelLayout( ModelData data )
	{
		int meshes = data.Meshes.Count;
		MeshMasks = new ulong[meshes];
		MeshLods = new int[meshes];

		static ulong Bit( int group ) => 1UL << Math.Min( group, 63 );

		MeshGroupNames.Add( "default" );
		var switched = new bool[meshes];
		foreach ( var group in data.BodyGroups )
		{
			var choices = new ulong[group.Choices.Count];
			for ( int c = 0; c < group.Choices.Count; c++ )
			{
				var bit = Bit( MeshGroupNames.Count );
				MeshGroupNames.Add( $"{group.Name}_{group.Choices[c].Name}" );
				choices[c] = bit;
				foreach ( var m in group.Choices[c].Meshes )
				{
					if ( m < 0 || m >= meshes ) continue;
					MeshMasks[m] |= bit;
					switched[m] = true;
				}
			}
			PartChoiceMasks.Add( choices );
		}

		for ( int m = 0; m < meshes; m++ )
			if ( !switched[m] ) MeshMasks[m] = Bit( 0 );

		// Native's goldens: every group for a model without body groups (models/dev/box.vmdl is FFFFFFFFFFFFFFFF)
		DefaultMask = PartChoiceMasks.Count == 0 ? ulong.MaxValue : Bit( 0 );
		foreach ( var choices in PartChoiceMasks )
			if ( choices.Length > 0 ) DefaultMask |= choices[0];

		for ( int l = 0; l < data.Lods.Count; l++ )
			foreach ( var m in data.Lods[l].Meshes )
				if ( m >= 0 && m < meshes && l < 31 ) MeshLods[m] |= 1 << l;
		for ( int m = 0; m < meshes; m++ )
			if ( MeshLods[m] == 0 ) MeshLods[m] = data.Lods.Count == 0 ? 1 : (int)((1u << Math.Min( data.Lods.Count, 31 )) - 1);

		var defaults = new List<string>();
		var index = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		SurfaceMaterial = new int[meshes][];
		for ( int m = 0; m < meshes; m++ )
		{
			var surfaces = data.Meshes[m].Surfaces;
			SurfaceMaterial[m] = new int[surfaces.Count];
			for ( int s = 0; s < surfaces.Count; s++ )
			{
				var path = surfaces[s].Material ?? "";
				if ( !index.TryGetValue( path, out var i ) )
				{
					i = defaults.Count;
					index[path] = i;
					defaults.Add( path );
				}
				SurfaceMaterial[m][s] = i;
			}
		}
		GroupMaterials.Add( [.. defaults] );

		foreach ( var skin in data.Skins )
		{
			MaterialGroups.Add( skin );
			var list = defaults.ToArray();
			for ( int m = 0; m < meshes; m++ )
			{
				var surfaces = data.Meshes[m].Surfaces;
				for ( int s = 0; s < surfaces.Count; s++ )
					if ( surfaces[s].SkinMaterials.TryGetValue( skin, out var replacement ) ) list[SurfaceMaterial[m][s]] = replacement;
			}
			GroupMaterials.Add( list );
		}
	}

	public int GroupIndex( Func<string, bool> matches )
	{
		for ( int i = 0; i < MaterialGroups.Count; i++ )
			if ( matches( MaterialGroups[i] ) ) return i;
		return -1;
	}

	public int LodCount( ModelData data ) => Math.Max( 1, data.Lods.Count );
}

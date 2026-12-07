using System.Runtime.CompilerServices;

namespace Frtbox;

internal static class ModelPartsStandIn
{
	// Carried by a stand-in model, drawn in place of another, so the masks saved with it may be the other model's
	internal const string StandInKey = "frtbox_stand_in";

	// By a model's parts, which it makes anew when it reloads
	static readonly ConditionalWeakTable<ModelParts, ulong[]> standIns = new();

	// Each of a stand-in's own masks picks exactly one choice of every part; one that doesn't is the replaced model's and would hide parts at random. Other models draw the mask as it is, as native does.
	internal static ulong Drawn( Model model, ulong mask )
	{
		var parts = model.Parts;
		if ( !standIns.TryGetValue( parts, out var masks ) )
		{
			masks = model.native.FindModelSubKey( StandInKey ).IsValid ? [.. parts.All.Select( p => p.Mask )] : [];
			standIns.AddOrUpdate( parts, masks );
		}

		foreach ( var part in masks )
			if ( System.Numerics.BitOperations.PopCount( mask & part ) != 1 ) return parts.DefaultMask;
		return mask;
	}
}

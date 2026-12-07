using System;
using System.Runtime.CompilerServices;

namespace Frtbox.Backend.Animation;

internal static class BoneMerge
{
	static readonly ConditionalWeakTable<AnimatedModelData, ConditionalWeakTable<AnimatedModelData, int[]>> maps = new();

	public static int[] Map( AnimatedModelData child, AnimatedModelData parent )
	{
		var perParent = maps.GetValue( child, _ => new() );
		// Found without the factory, which captures the child: making it would allocate on every frame's lookup
		return perParent.TryGetValue( parent, out var cached ) ? cached : Make( perParent, child, parent );
	}

	static int[] Make( ConditionalWeakTable<AnimatedModelData, int[]> perParent, AnimatedModelData child, AnimatedModelData parent ) => perParent.GetValue( parent, p =>
	{
		var map = new int[child.BoneCount];
		for ( var i = 0; i < map.Length; i++ ) map[i] = p.FindBone( child.Bones[i].Name );
		return map;
	} );
}

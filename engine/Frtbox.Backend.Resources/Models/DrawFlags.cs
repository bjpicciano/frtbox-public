using Frtbox.Backend.Bindings;
using Sandbox;

namespace Frtbox.Backend.Resources;

// Native's goldens: a mesh loaded without a device keeps only bit 31 (blending); no shadow fast path flag, and no lightmap flag from source.
internal static class DrawFlags
{
	public const int AlphaBlended = unchecked((int)0x80000000);

	static readonly StringToken Translucent = new( "translucent" );

	public static bool IsTranslucent( IIMaterial material ) => material is not null && material.GetIntAttributeOrDefault( Translucent, 0 ) != 0;

	public static int Of( IIMaterial material ) => IsTranslucent( material ) ? AlphaBlended : 0;
}

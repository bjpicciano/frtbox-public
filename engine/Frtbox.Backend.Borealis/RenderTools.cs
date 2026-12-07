using System;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Borealis;

// No world wind (nothing sets native's r_world_wind_*); texture LOD scales at Borealis's RenderView defaults
internal sealed unsafe class RenderTools : IRenderToolsStatic
{
	void IRenderToolsStatic.GetWorldWind( IntPtr pStrengthFreq, IntPtr pDir )
	{
		if ( pStrengthFreq != IntPtr.Zero ) *(System.Numerics.Vector4*)pStrengthFreq = default;
		if ( pDir != IntPtr.Zero ) *(System.Numerics.Vector4*)pDir = new( 1, 0, 0, 0 );
	}

	float IRenderToolsStatic.GetTextureLodScale( bool bFallback ) => bFallback ? 2.0f : 1.0f;
}

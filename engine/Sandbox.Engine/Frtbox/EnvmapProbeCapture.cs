namespace Sandbox;

// Not a doc comment: the editor shows the type's description from its upstream part.
public sealed partial class EnvmapProbe
{
	// A baked probe whose bake isn't here (s&box's, compiled, which is never read) captures once when enabled
	internal bool CapturesInPlaceOfBake => Graphics.IsAvailable && Mode == EnvmapProbeMode.Baked && (BakedTexture is null || BakedTexture.IsError);

	bool RendersDynamically => Mode == EnvmapProbeMode.Realtime || CapturesInPlaceOfBake;

	CubemapDynamicUpdate Strategy => CapturesInPlaceOfBake ? CubemapDynamicUpdate.OnEnabled : UpdateStrategy;

	// A new cube holds no capture, so the renderer's scheduler takes its next capture as a first one
	internal int CubesMade { get; private set; }

	// Its bake was made anew under the same texture: what draws it reads it again
	internal void Redraw( Texture texture )
	{
		if ( BakedTexture == texture && _sceneObject.IsValid() ) _sceneObject.RenderDirty();
	}
}

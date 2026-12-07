using Frtbox.Audio.Spatial;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed class PathEffect : NativeObject, ICPathEffect
{
	readonly IPathEffect effect = SpatialAudio.Current.CreatePath();
	readonly float[] sh = new float[4];

	protected override bool DeferOnFree => true;
	protected override void OnFree() { effect.Dispose(); base.OnFree(); }

	void ICPathEffect.Dispose() { }

	void ICPathEffect.Apply( float sh0, float sh1, float sh2, float sh3, float eq0, float eq1, float eq2, ICAudioMixDeviceBuffers input, ICAudioMixDeviceBuffers output )
	{
		var i = MixDeviceBuffers.Of( input );
		var o = MixDeviceBuffers.Of( output );
		if ( i is null || o is null ) return;
		(sh[0], sh[1], sh[2], sh[3]) = (sh0, sh1, sh2, sh3);
		effect.Apply( sh, eq0, eq1, eq2, i, o );
	}

	sealed class Factory : ICPathEffectStatic
	{
		ICPathEffect ICPathEffectStatic.Create() => new PathEffect();
	}
}

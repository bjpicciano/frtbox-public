using Frtbox.Audio.Spatial;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed class ReverbEffect : NativeObject, ICReverbEffect
{
	readonly IReverbEffect effect = SpatialAudio.Current.CreateReverb();

	protected override bool DeferOnFree => true;
	protected override void OnFree() { effect.Dispose(); base.OnFree(); }

	void ICReverbEffect.Dispose() { }

	void ICReverbEffect.Apply( float t60Low, float t60Mid, float t60High, ICAudioMixDeviceBuffers input, ICAudioMixDeviceBuffers output )
	{
		var i = MixDeviceBuffers.Of( input );
		var o = MixDeviceBuffers.Of( output );
		if ( i is null || o is null ) return;
		effect.Apply( t60Low, t60Mid, t60High, i, o );
	}

	sealed class Factory : ICReverbEffectStatic
	{
		ICReverbEffect ICReverbEffectStatic.Create() => new ReverbEffect();
	}
}

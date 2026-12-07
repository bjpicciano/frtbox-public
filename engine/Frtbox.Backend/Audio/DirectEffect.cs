using Frtbox.Audio.Spatial;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed class DirectEffect : NativeObject, ICDirectEffect
{
	readonly IDirectEffect effect = SpatialAudio.Current.CreateDirect();

	protected override bool DeferOnFree => true;
	protected override void OnFree() { effect.Dispose(); base.OnFree(); }

	void ICDirectEffect.Dispose() { }

	void ICDirectEffect.Apply( float distanceAtten, float air0, float air1, float air2, float occlusion, float tx0, float tx1, float tx2, ICAudioMixDeviceBuffers input, ICAudioMixDeviceBuffers output )
	{
		var i = MixDeviceBuffers.Of( input );
		var o = MixDeviceBuffers.Of( output );
		if ( i is null || o is null ) return;
		effect.Apply( new DirectEffectParams( distanceAtten, air0, air1, air2, occlusion, tx0, tx1, tx2 ), i, o );
	}

	sealed class Factory : ICDirectEffectStatic
	{
		ICDirectEffect ICDirectEffectStatic.Create() => new DirectEffect();
	}
}

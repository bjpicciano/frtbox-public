using Frtbox.Audio.Spatial;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed class BinauralEffect : NativeObject, ICBinauralEffect
{
	readonly IBinauralEffect effect = SpatialAudio.Current.CreateBinaural();

	protected override bool DeferOnFree => true;
	protected override void OnFree() { effect.Dispose(); base.OnFree(); }

	void ICBinauralEffect.Dispose() { }

	void ICBinauralEffect.Apply( Vector3 direction, float spatialBlend, bool useNearestInterpolation, ICAudioMixDeviceBuffers input, ICAudioMixDeviceBuffers output )
	{
		var i = MixDeviceBuffers.Of( input );
		var o = MixDeviceBuffers.Of( output );
		if ( i is null || o is null ) return;
		effect.Apply( new System.Numerics.Vector3( direction.x, direction.y, direction.z ), spatialBlend, useNearestInterpolation, i, o );
	}

	sealed class Factory : ICBinauralEffectStatic
	{
		ICBinauralEffect ICBinauralEffectStatic.Create() => new BinauralEffect();
	}
}

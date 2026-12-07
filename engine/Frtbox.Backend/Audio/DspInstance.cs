using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

// The def names ProcessChannel's first argument pOutput, but managed passes the source first.
internal sealed class DspInstance( Frtbox.Audio.Dsp.DspInstance instance ) : NativeObject, IDspInstance
{
	protected override bool DeferOnFree => true;
	protected override void OnFree() { instance.Dispose(); base.OnFree(); }

	void IDspInstance.Dispose() { }

	void IDspInstance.ProcessChannel( ICAudioMixBuffer source, ICAudioMixBuffer destination, int channel )
	{
		if ( source is MixBuffer s && destination is MixBuffer d ) instance.ProcessChannel( channel, s.Buffer.Samples, d.Buffer.Samples );
	}
}

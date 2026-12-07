using System;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed class AudioProcessor( Frtbox.Audio.Dsp.AudioProcessor processor ) : NativeObject, ICAudioProcessor
{
	protected override bool DeferOnFree => true;
	protected override void OnFree() { processor.Dispose(); base.OnFree(); }

	void ICAudioProcessor.Dispose() { }

	void ICAudioProcessor.Process( ICAudioMixDeviceBuffers input, ICAudioMixDeviceBuffers output, int channelCount )
	{
		var i = MixDeviceBuffers.Of( input );
		var o = MixDeviceBuffers.Of( output );
		if ( i is not null && o is not null ) processor.Process( i, o, channelCount );
	}

	bool ICAudioProcessor.SetControlParameter( Sandbox.StringToken name, float value ) =>
		Sandbox.StringToken.GetValue( name.Value ) is { } n && processor.SetControlParameter( n, value );

	bool ICAudioProcessor.SetNameParameter( Sandbox.StringToken name, Sandbox.StringToken value ) =>
		Sandbox.StringToken.GetValue( name.Value ) is { } n && processor.SetNameParameter( n, Sandbox.StringToken.GetValue( value.Value ) ?? "" );

	static int Channels( int channels ) => Math.Clamp( channels, 1, Frtbox.Audio.MixFormat.MaxChannels );

	// The wrapper owns the processor and disposes it when freed
#pragma warning disable CA2000
	sealed class Factory : ICAudioProcessorStatic
	{
		ICAudioProcessor ICAudioProcessorStatic.CreateDelay( int channels ) => new AudioProcessor( Frtbox.Audio.Dsp.AudioProcessor.CreateDelay( Channels( channels ) ) );
		ICAudioProcessor ICAudioProcessorStatic.CreatePitchShift( int channels ) => new AudioProcessor( Frtbox.Audio.Dsp.AudioProcessor.CreatePitchShift( Channels( channels ) ) );
	}
#pragma warning restore CA2000
}

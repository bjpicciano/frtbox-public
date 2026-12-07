using System;
using Frtbox.Audio;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed class AudioMixer( SfxTable sfx, SoundVoice voice ) : NativeObject, ICAudioMixer
{
	public SoundVoice Voice => voice;

	protected override bool DeferOnFree => true;

	protected override void OnFree()
	{
		voice.Dispose();
		base.OnFree();
	}

	void ICAudioMixer.Dispose() { }

	int ICAudioMixer.GetSamplePosition() => (int)Math.Min( voice.SamplePosition, int.MaxValue );
	void ICAudioMixer.SetSamplePosition( int position ) => voice.SamplePosition = Math.Max( 0, position );
	bool ICAudioMixer.ShouldContinueMixing() => voice.ShouldContinueMixing;
	bool ICAudioMixer.IsReadyToMix() => voice.IsReadyToMix;
	void ICAudioMixer.SetSampleEnd( uint end ) => voice.SetSampleEnd( end );
	void ICAudioMixer.DelayOrSkipSamples( int samples ) => voice.DelayOrSkipSamples( samples );
	int ICAudioMixer.GetPositionForSave() => voice.GetPositionForSave();
	void ICAudioMixer.SetPositionFromSaved( int position ) => voice.SetPositionFromSaved( position );
	ICSfxTable ICAudioMixer.GetSfxTable() => sfx;
	int ICAudioMixer.GetSampleCount() => (int)Math.Clamp( voice.SampleCount, 0, int.MaxValue );
	int ICAudioMixer.GetChannelCount() => Math.Max( 1, voice.ChannelCount );
	bool ICAudioMixer.SetTimeScale( float scale ) => voice.SetTimeScale( scale );
	void ICAudioMixer.EnableLooping( bool enable ) => voice.EnableLooping( enable );

	audio_source_indexstate_t ICAudioMixer.GetIndexState()
	{
		var s = voice.GetIndexState();
		return new audio_source_indexstate_t
		{
			m_nPacketIndex = s.PacketIndex,
			m_nBufferSampleOffset = s.BufferSampleOffset,
			m_nSampleFracOffset = s.SampleFracOffset,
			m_nDelaySamples = s.DelaySamples,
		};
	}

	void ICAudioMixer.UpdateMixerState( audio_source_indexstate_t s ) =>
		voice.UpdateIndexState( new VoiceIndexState( s.m_nPacketIndex, s.m_nBufferSampleOffset, s.m_nSampleFracOffset, s.m_nDelaySamples ) );

	bool ICAudioMixer.TrySample( float pitch, ICAudioMixDeviceBuffers buffers, bool mixSamples, out int samplePosition )
	{
		samplePosition = 0;
		var set = MixDeviceBuffers.Of( buffers );
		if ( voice.IsReadyToMix && voice.ShouldContinueMixing )
		{
			if ( set is null || set.ChannelCount != Math.Max( 1, voice.ChannelCount ) ) return false;
			if ( mixSamples ) voice.ReadToBuffer( pitch, set );
			else voice.Advance( pitch );
		}
		else
		{
			set?.Silence();
		}

		samplePosition = (int)Math.Min( voice.SamplePosition, int.MaxValue );
		return true;
	}
}

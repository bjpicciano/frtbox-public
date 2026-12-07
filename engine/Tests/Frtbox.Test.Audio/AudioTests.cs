using Frtbox.Audio.Decoding;
using static Frtbox.Audio.Tests.Fixtures;

namespace Frtbox.Audio.Tests;

[TestClass]
public class AudioTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow( "tone_stereo_44100_16.flac", SourceEncoding.Flac, 44100, 22050, 85.0 )]
	[DataRow( "tone_stereo_44100.ogg", SourceEncoding.Vorbis, 44100, 44100, 25.0 )]
	[DataRow( "tone_mono_48000.opus", SourceEncoding.Opus, 48000, 48000, 20.0 )]
	[DataRow( "tone_mono_44100.mp3", SourceEncoding.Mp3, 44100, 44100, 15.0 )]
	public void EachFormatDecodesToItsSource( string file, SourceEncoding encoding, int rate, int frames, double minSnr )
	{
		var decoded = AudioDecoders.DecodeAll( Read( file ) );
		Assert.AreEqual( encoding, decoded.Encoding );
		Assert.AreEqual( rate, decoded.SampleRate );
		Assert.AreEqual( frames, decoded.Frames );

		double[] freqs = decoded.Channels == 1 ? [440] : [440, 660];
		var expected = Tone( rate, frames, 0.5f, freqs );
		for ( var c = 0; c < decoded.Channels; c++ )
		{
			var snr = Snr( Channel( expected, decoded.Channels, c ), Channel( decoded.Samples, decoded.Channels, c ), 2000, frames - 4000 );
			TestContext.WriteLine( $"{file} ch{c}: {snr:F1} dB" );
			Assert.IsTrue( snr >= minSnr, $"{file} ch{c}: SNR {snr:F1} dB" );
		}
	}

	[TestMethod]
	public void WavDecodesToItsSource()
	{
		var source = Tone( 44100, 4410, 0.5f, 440, 660 );
		var decoded = AudioDecoders.DecodeAll( Wav( source, 2, 44100, WavSample.S16 ) );
		Assert.AreEqual( (2, 44100, 4410), (decoded.Channels, decoded.SampleRate, decoded.Frames) );
		Assert.IsTrue( Snr( source, decoded.Samples ) >= 90 );
	}

	[TestMethod]
	public void AVoiceMixesItsSourceSampleExact()
	{
		var samples = new float[5000 * 2];
		for ( var i = 0; i < 5000; i++ ) (samples[i * 2], samples[i * 2 + 1]) = (i / 32768f, -i / 32768f);

		using var voice = SoundSource.FromFloat( "ramp", samples, 2, MixFormat.SampleRate ).CreateVoice()!;
		using var output = new MixBufferSet( voice.ChannelCount );
		var left = new float[10 * MixFormat.BufferFrames];
		for ( var b = 0; b < 10; b++ )
		{
			voice.ReadToBuffer( 1, output );
			output.Channel( 0 ).CopyTo( left.AsSpan( b * MixFormat.BufferFrames ) );
		}

		CollectionAssert.AreEqual( Channel( samples, 2, 0 ), left[..5000] );
		Assert.IsTrue( left[5000..].All( v => v == 0 ), "silence after the end" );
		Assert.IsFalse( voice.ShouldContinueMixing );
	}
}

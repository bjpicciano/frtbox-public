using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Sandbox.Audio;
using NativeEngine;

namespace ResourceTests;

[TestClass]
public class SoundCompressionTests
{
	/// <summary>
	/// tone.ogg as this engine plays it, from its source: f&amp;rtbox compiles nothing, so what only Valve's sound compiler
	/// decided (compression, preserved payloads, resampling) has nothing to test.
	/// </summary>
	static (byte[] Payload, int Rate, int Channels, int Frames) ToneOgg()
	{
		var bytes = File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Resources", "Audio", "tone.ogg" ) );
		var data = SoundData.FromOGG( bytes );
		return (bytes, (int)data.SampleRate, data.Channels, (int)data.SampleCount);
	}

	// Change the identification packet's rate and repair its Ogg page checksum.
	// Vorbis audio packets are independent of this rate, so no encoder is needed.
	static byte[] VorbisWithRate( byte[] source, int rate )
	{
		var segments = source[26];
		var packet = 27 + segments;
		Assert.IsTrue( source.AsSpan( packet, 7 ).SequenceEqual( "\x01vorbis"u8 ) );
		BitConverter.GetBytes( rate ).CopyTo( source, packet + 12 );
		RepairOggPage( source, 0 );
		return source;
	}

	static int RepairOggPage( byte[] source, int page )
	{
		Array.Clear( source, page + 22, 4 );
		var segments = source[page + 26];
		var end = page + 27 + segments;
		for ( var i = 0; i < segments; i++ ) end += source[page + 27 + i];
		uint crc = 0;
		for ( var i = page; i < end; i++ )
		{
			crc ^= (uint)source[i] << 24;
			for ( var bit = 0; bit < 8; bit++ )
				crc = (crc << 1) ^ ((crc & 0x80000000) != 0 ? 0x04c11db7u : 0);
		}
		BitConverter.GetBytes( crc ).CopyTo( source, page + 22 );
		return end;
	}

	[TestMethod]
	[DataRow( 65536 )]
	[DataRow( 96000 )]
	[DataRow( 192000 )]
	public void DecodesHighRateVorbisToPcm( int rate )
	{
		var source = File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Resources", "Audio", "tone.ogg" ) );
		var original = SoundData.FromOGG( source );
		var decoded = SoundData.FromOGG( VorbisWithRate( source, rate ) );
		Assert.AreEqual( (uint)rate, decoded.SampleRate );
		Assert.AreEqual( original.SampleCount, decoded.SampleCount );
		CollectionAssert.AreEqual( original.PCMData, decoded.PCMData );
		Assert.AreEqual( (float)decoded.SampleCount / rate, decoded.Duration );
	}

	[TestMethod]
	public void DecodesAndMixesMatchingVorbisChains()
	{
		var source = File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Resources", "Audio", "tone.ogg" ) );
		var decoded = SoundData.FromOGG( source );
		var chain = ChainedVorbis( source, (byte[])source.Clone() );
		var chained = SoundData.FromOGG( chain );
		Assert.AreEqual( decoded.SampleCount * 2, chained.SampleCount );
		CollectionAssert.AreEqual( decoded.PCMData.Concat( decoded.PCMData ).ToArray(), chained.PCMData );

		using var sampler = VorbisSampler( chain, (int)chained.SampleRate, chained.Channels, (int)chained.SampleCount );
		Assert.IsTrue( sampler.IsReadyToMix );
		for ( var i = 0; i < 400 && sampler.ShouldContinueMixing; i++ ) sampler.Sample( 1 );
		Assert.IsTrue( sampler.SamplePosition >= decoded.SampleCount );
		Assert.IsFalse( sampler.ShouldContinueMixing );
	}

	[TestMethod]
	public void RejectsVorbisChainsWithDifferentRates()
	{
		var source = File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Resources", "Audio", "tone.ogg" ) );
		var chain = ChainedVorbis( source, VorbisWithRate( (byte[])source.Clone(), 48000 ) );
		Assert.ThrowsException<ArgumentException>( () => SoundData.FromOGG( chain ) );
	}

	static byte[] ChainedVorbis( byte[] first, byte[] second )
	{
		// Each logical stream needs a distinct serial number on all of its pages.
		var serial = BitConverter.GetBytes( BitConverter.ToUInt32( first, 14 ) ^ 1u );
		for ( var page = 0; page < second.Length; page = RepairOggPage( second, page ) )
			serial.CopyTo( second, page + 14 );
		return first.Concat( second ).ToArray();
	}

	[TestMethod]
	[DataRow( "open" )]
	[DataRow( "rate" )]
	[DataRow( "channels" )]
	[DataRow( "frames" )]
	[DataRow( "high-rate" )]
	public void FailedVorbisMixerFinishesInsteadOfRemainingAnActiveVoice( string failure )
	{
		var tone = ToneOgg();
		var source = tone.Payload;
		var rate = tone.Rate;
		var channels = tone.Channels;
		var frames = tone.Frames;
		switch ( failure )
		{
			case "open": source[0] = 0; break;
			case "rate": rate++; break;
			case "channels": channels++; break;
			case "frames": frames++; break;
			case "high-rate": source = VorbisWithRate( source, 96000 ); rate = 96000 & 0xffff; break;
		}

		using var sampler = VorbisSampler( source, rate, channels, frames );
		Assert.IsFalse( sampler.IsReadyToMix );
		Assert.IsFalse( sampler.ShouldContinueMixing );
		// A later seek/sample must not reopen a failed decoder or revive the voice.
		sampler.SamplePosition = 0;
		sampler.Sample( 1 );
		Assert.IsFalse( sampler.IsReadyToMix );
		Assert.IsFalse( sampler.ShouldContinueMixing );
	}

	[TestMethod]
	public void ValidVorbisMixerAdvancesAndFinishes()
	{
		var tone = ToneOgg();
		using var sampler = VorbisSampler( tone.Payload, tone.Rate, tone.Channels, tone.Frames );
		Assert.IsTrue( sampler.IsReadyToMix );
		for ( var i = 0; i < 200 && sampler.ShouldContinueMixing; i++ ) sampler.Sample( 1 );
		Assert.IsTrue( sampler.SamplePosition > 0 );
		Assert.IsFalse( sampler.ShouldContinueMixing );
	}

	[TestMethod]
	[DataRow( false )]
	[DataRow( true )]
	public async Task FailedVorbisSampleExtractionReturnsPromptly( bool interleaved )
	{
		var tone = ToneOgg();
		var source = tone.Payload;
		source[0] = 0;
		var native = VorbisSound( source, tone.Rate, tone.Channels, tone.Frames );
		// Wrap the in-memory sound without the public factory's headless-mode early return.
		var sound = (SoundFile)Activator.CreateInstance( typeof( SoundFile ), BindingFlags.Instance | BindingFlags.NonPublic,
			null, new object[] { native }, null );
		var timer = Stopwatch.StartNew();
		var samples = await (interleaved ? sound.GetSamplesInterleavedAsync() : sound.GetSamplesAsync());
		Assert.IsNull( samples );
		Assert.IsTrue( timer.Elapsed < TimeSpan.FromSeconds( 1 ), $"Permanent decoder failure took {timer.Elapsed.TotalSeconds:F2} seconds to return" );
	}

	[TestMethod]
	public async Task MonoSamplesAverageLoudStereoInsteadOfClipping()
	{
		// Unsigned 8-bit stereo at 0.75 of full scale goes through the mixer downmix path
		const int frames = 1024;
		var source = Enumerable.Repeat( (byte)224, frames * 2 ).ToArray();
		CSfxTable native;
		unsafe
		{
			fixed ( byte* data = source )
			{
				native = g_pSoundSystem.CreateSound( $"pcm8_test_{Guid.NewGuid():N}.vsnd", 2, 44100,
					(int)SoundFormat.PCM8, frames, frames / 44100.0f, -1, 0, (IntPtr)data, source.Length );
			}
		}
		var sound = (SoundFile)Activator.CreateInstance( typeof( SoundFile ), BindingFlags.Instance | BindingFlags.NonPublic,
			null, new object[] { native }, null );

		var samples = await sound.GetSamplesAsync();
		Assert.AreEqual( frames, samples.Length );
		// Summing the channels instead would clamp every sample to 32767
		Assert.IsTrue( samples.All( x => Math.Abs( x - 0x6060 ) <= 1 ), $"Expected the channel average 24672, got {samples.Min()}..{samples.Max()}" );
	}

	static AudioSampler VorbisSampler( byte[] source, int rate, int channels, int frames )
		=> new( VorbisSound( source, rate, channels, frames ).CreateMixer() );

	static unsafe CSfxTable VorbisSound( byte[] source, int rate, int channels, int frames )
	{
		fixed ( byte* data = source )
		{
			// Use an in-memory native sound so decoder lifecycle tests need no device or async file load.
			var sound = g_pSoundSystem.CreateSound( $"vorbis_test_{Guid.NewGuid():N}.vsnd", channels, rate,
				(int)SoundFormat.Vorbis, frames, (float)frames / rate, -1, 0, (IntPtr)data, source.Length );
			Assert.IsFalse( sound.IsNull );
			return sound;
		}
	}
}

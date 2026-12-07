using System.Numerics;

namespace Frtbox.Audio.Spatial;

// A Steam Audio implementation replaces SpatialAudio.Current at startup, before any effect exists. Directions are in the
// listener's frame with the engine's axes: +X forward, +Y left, +Z up.
public interface ISpatialAudio
{
	string Name { get; }
	IBinauralEffect CreateBinaural();
	IDirectEffect CreateDirect();
	IReverbEffect CreateReverb();
	IPathEffect CreatePath();
}

public static class SpatialAudio
{
	static ISpatialAudio _current = FallbackSpatialAudio.Instance;

	public static ISpatialAudio Current
	{
		get => Volatile.Read( ref _current );
		set => Volatile.Write( ref _current, value ?? FallbackSpatialAudio.Instance );
	}
}

// A spatial blend of 0 leaves the sound unspatialised (upmixed), 1 fully positioned.
public interface IBinauralEffect : IDisposable
{
	void Apply( Vector3 direction, float spatialBlend, bool useNearestInterpolation, MixBufferSet input, MixBufferSet output );
}

// Bands ≈0–800 Hz, 800 Hz–8 kHz, 8 kHz+. Gains glide from the previous buffer's across the buffer.
public interface IDirectEffect : IDisposable
{
	void Apply( in DirectEffectParams parameters, MixBufferSet input, MixBufferSet output );
}

// Occlusion 1 is unoccluded; the occluded share is passed through Transmission0–Transmission2.
public readonly record struct DirectEffectParams( float DistanceAttenuation, float AirAbsorption0, float AirAbsorption1, float AirAbsorption2,
	float Occlusion, float Transmission0, float Transmission1, float Transmission2 )
{
	public float BandGain( int band )
	{
		var air = band switch { 0 => AirAbsorption0, 1 => AirAbsorption1, _ => AirAbsorption2 };
		var tx = band switch { 0 => Transmission0, 1 => Transmission1, _ => Transmission2 };
		return DistanceAttenuation * air * (Occlusion + (1 - Occlusion) * tx);
	}
}

// Decay times are seconds to fall 60 dB, in three bands.
public interface IReverbEffect : IDisposable
{
	void Apply( float t60Low, float t60Mid, float t60High, MixBufferSet input, MixBufferSet output );
}

// No managed code calls it yet.
public interface IPathEffect : IDisposable
{
	void Apply( ReadOnlySpan<float> shCoefficients, float eq0, float eq1, float eq2, MixBufferSet input, MixBufferSet output );
}

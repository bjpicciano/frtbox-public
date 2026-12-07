using System.Text.Json;

namespace Frtbox.Audio;

// rate, compress and bitrate only shaped the native compiled file and are ignored: the mixer resamples whatever rate the source has.
public sealed record SoundImportSettings
{
	public bool Loop { get; init; }

	// Seconds.
	public double Start { get; init; }

	// Seconds, 0 for the end of the sound.
	public double End { get; init; }

	public bool ForceMono { get; init; }
	public bool TrimSilence { get; init; }
	public bool Normalize { get; init; }

	// dB.
	public double Gain { get; init; }

	public static SoundImportSettings? Parse( string json )
	{
		try
		{
			using var doc = JsonDocument.Parse( json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } );
			var root = doc.RootElement;
			if ( root.ValueKind != JsonValueKind.Object ) return null;
			return new SoundImportSettings
			{
				Loop = Bool( root, "loop" ),
				Start = Number( root, "start" ),
				End = Number( root, "end" ),
				ForceMono = Bool( root, "forceMono" ),
				TrimSilence = Bool( root, "trimSilence" ),
				Normalize = Bool( root, "normalize" ),
				Gain = Number( root, "gain" ),
			};
		}
		catch ( JsonException )
		{
			return null;
		}
	}

	static bool Bool( JsonElement e, string name ) =>
		e.TryGetProperty( name, out var v ) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse( v.GetString(), out var b ) && b));

	static double Number( JsonElement e, string name )
	{
		if ( !e.TryGetProperty( name, out var v ) ) return 0;
		if ( v.ValueKind == JsonValueKind.Number && v.TryGetDouble( out var d ) ) return d;
		return v.ValueKind == JsonValueKind.String && double.TryParse( v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var s ) ? s : 0;
	}

	// A loop set here replaces the file's own markers; without one, the file's cue or smpl loop stays.
	public SoundLoadOptions ToLoadOptions( SoundLoadOptions? baseOptions = null ) => (baseOptions ?? SoundLoadOptions.Default) with
	{
		LoopStartSeconds = Loop ? Math.Max( 0, Start ) : null,
		LoopEndSeconds = Loop ? Math.Max( 0, End ) : null,
		ForceMono = ForceMono,
		TrimSilence = TrimSilence,
		Normalize = Normalize,
		GainDb = Gain,
	};
}

internal static class SoundProcessing
{
	// -60 dBFS.
	const float SilenceThreshold = 0.001f;

	public static bool Needed( SoundLoadOptions o ) => o.GainDb != 0 || o.ForceMono || o.Normalize || o.TrimSilence;

	public static (float[] Samples, int Channels, long TrimmedStart) Apply( float[] samples, int channels, SoundLoadOptions o )
	{
		if ( o.ForceMono && channels > 1 )
		{
			var mono = new float[samples.Length / channels];
			for ( var f = 0; f < mono.Length; f++ )
			{
				float sum = 0;
				for ( var c = 0; c < channels; c++ ) sum += samples[f * channels + c];
				mono[f] = sum / channels;
			}
			samples = mono;
			channels = 1;
		}

		long trimmed = 0;
		if ( o.TrimSilence )
		{
			var frames = samples.Length / channels;
			var first = 0;
			while ( first < frames && Silent( samples, first, channels ) ) first++;
			var last = frames;
			while ( last > first && Silent( samples, last - 1, channels ) ) last--;
			if ( first > 0 || last < frames )
			{
				samples = samples.AsSpan( first * channels, (last - first) * channels ).ToArray();
				trimmed = first;
			}
		}

		var gain = MathF.Pow( 10, (float)o.GainDb / 20 );
		if ( o.Normalize )
		{
			var peak = 0f;
			foreach ( var s in samples ) peak = MathF.Max( peak, MathF.Abs( s ) );
			if ( peak > 0 ) gain = 1 / peak * gain;
		}
		if ( gain != 1 ) MixOps.Scale( samples, gain );
		return (samples, channels, trimmed);
	}

	static bool Silent( float[] s, int frame, int channels )
	{
		for ( var c = 0; c < channels; c++ )
			if ( MathF.Abs( s[frame * channels + c] ) > SilenceThreshold ) return false;
		return true;
	}
}

namespace Frtbox.Audio.Dsp;

// Runs on the mixing thread; the managed processors set parameters from there too, inside Process.
public abstract class AudioProcessor : IDisposable
{
	protected AudioProcessor( int channels )
	{
		if ( channels is < 1 or > MixFormat.MaxChannels ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		Channels = channels;
	}

	public int Channels { get; }

	public static AudioProcessor CreateDelay( int channels ) => new DelayProcessor( channels );

	public static AudioProcessor CreatePitchShift( int channels ) => new PitchShiftProcessor( channels );

	public void Process( MixBufferSet input, MixBufferSet output, int channelCount )
	{
		channelCount = Math.Min( channelCount, Math.Min( Channels, Math.Min( input.ChannelCount, output.ChannelCount ) ) );
		for ( var c = 0; c < channelCount; c++ ) ProcessChannel( c, input.Channel( c ), output.Channel( c ) );
	}

	protected abstract void ProcessChannel( int channel, ReadOnlySpan<float> input, Span<float> output );

	public abstract bool SetControlParameter( string name, float value );

	public virtual bool SetNameParameter( string name, string value ) => false;

	public virtual void Dispose() { }
}

sealed class DelayProcessor : AudioProcessor
{
	const float MaxDelayMs = 3000;
	readonly DelayLine[] _lines;
	float _delayFrames = 0.2f * MixFormat.SampleRate;
	float _gain = 0.5f;
	float _feedback;

	public DelayProcessor( int channels ) : base( channels )
	{
		_lines = new DelayLine[channels];
		for ( var c = 0; c < channels; c++ ) _lines[c] = new DelayLine( (int)(MaxDelayMs / 1000 * MixFormat.SampleRate) );
	}

	public override bool SetControlParameter( string name, float value )
	{
		switch ( name )
		{
			case "delay": _delayFrames = Math.Clamp( value, 1, MaxDelayMs ) / 1000 * MixFormat.SampleRate; return true;
			case "gain": _gain = MathF.Pow( 10, value / 20 ); return true;
			// Managed code never sets feedback (DelayProcessor sends delay and gain), so the echo is a single repeat.
			case "feedback": _feedback = Math.Clamp( value, 0, 0.95f ); return true;
			default: return false;
		}
	}

	protected override void ProcessChannel( int channel, ReadOnlySpan<float> input, Span<float> output )
	{
		var line = _lines[channel];
		var d = (int)_delayFrames;
		for ( var i = 0; i < input.Length; i++ )
		{
			var echo = line.Read( d );
			var x = input[i];
			line.Write( x + echo * _feedback );
			output[i] = x + echo * _gain;
		}
	}
}

// Two read heads sweep a 40 ms window at the shifted rate, crossfaded so each jumps back while the other carries the sound.
sealed class PitchShiftProcessor : AudioProcessor
{
	const int Window = (int)(0.040 * MixFormat.SampleRate);
	readonly DelayLine[] _lines;
	readonly float[] _phase;
	float _pitch = 1;

	public PitchShiftProcessor( int channels ) : base( channels )
	{
		_lines = new DelayLine[channels];
		_phase = new float[channels];
		for ( var c = 0; c < channels; c++ ) _lines[c] = new DelayLine( Window * 2 + 4 );
	}

	public override bool SetControlParameter( string name, float value )
	{
		if ( name != "pitchScale" ) return false;
		_pitch = Math.Clamp( value, 0.5f, 2f );
		return true;
	}

	protected override void ProcessChannel( int channel, ReadOnlySpan<float> input, Span<float> output )
	{
		var line = _lines[channel];
		if ( MathF.Abs( _pitch - 1 ) < 1e-4f )
		{
			for ( var i = 0; i < input.Length; i++ ) line.Write( input[i] );
			input.CopyTo( output );
			return;
		}

		// The delay changes by (1 - pitch) per sample: shrinking delay reads faster (higher pitch).
		var rate = (1 - _pitch) / Window;
		var phase = _phase[channel];
		for ( var i = 0; i < input.Length; i++ )
		{
			line.Write( input[i] );
			phase += rate;
			phase -= MathF.Floor( phase );
			var p2 = phase + 0.5f;
			p2 -= MathF.Floor( p2 );
			var a = line.Read( 1 + phase * Window );
			var b = line.Read( 1 + p2 * Window );
			var wa = 1 - MathF.Abs( 2 * phase - 1 );
			var wb = 1 - MathF.Abs( 2 * p2 - 1 );
			output[i] = a * wa + b * wb;
		}
		_phase[channel] = phase;
	}
}

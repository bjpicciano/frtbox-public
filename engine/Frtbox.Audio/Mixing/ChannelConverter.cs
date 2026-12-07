namespace Frtbox.Audio;

// WAV/SDL channel order. Downmixing to mono averages the channels, as the native engine's sample export did (so loud
// stereo doesn't clip).
public sealed class ChannelConverter
{
	readonly float[] _matrix;

	public int Inputs { get; }
	public int Outputs { get; }

	public ChannelConverter( int inputs, int outputs )
	{
		if ( inputs < 1 || outputs < 1 ) throw new ArgumentOutOfRangeException( nameof( inputs ) );
		Inputs = inputs;
		Outputs = outputs;
		_matrix = BuildMatrix( inputs, outputs );
	}

	public float Gain( int output, int input ) => _matrix[output * Inputs + input];

	public void Convert( ReadOnlySpan<float> input, Span<float> output, int frames )
	{
		if ( Inputs == Outputs )
		{
			input[..(frames * Inputs)].CopyTo( output );
			return;
		}

		for ( var f = 0; f < frames; f++ )
		{
			var src = input.Slice( f * Inputs, Inputs );
			var dst = output.Slice( f * Outputs, Outputs );
			for ( var o = 0; o < Outputs; o++ )
			{
				float sum = 0;
				var row = _matrix.AsSpan( o * Inputs, Inputs );
				for ( var i = 0; i < Inputs; i++ ) sum += src[i] * row[i];
				dst[o] = sum;
			}
		}
	}

	static float[] BuildMatrix( int inputs, int outputs )
	{
		var m = new float[outputs * inputs];
		void Set( int o, int i, float g ) { if ( o < outputs && i < inputs ) m[o * inputs + i] = g; }

		if ( inputs == outputs )
		{
			for ( var c = 0; c < inputs; c++ ) Set( c, c, 1 );
			return m;
		}

		if ( outputs == 1 )
		{
			for ( var i = 0; i < inputs; i++ ) Set( 0, i, 1f / inputs );
			return m;
		}

		if ( inputs == 1 )
		{
			Set( 0, 0, 1 );
			Set( 1, 0, 1 );
			return m;
		}

		if ( outputs == 2 )
		{
			const float h = 0.70710677f;
			var roles = Roles( inputs );
			for ( var i = 0; i < inputs; i++ )
			{
				switch ( roles[i] )
				{
					case Role.Left: Set( 0, i, 1 ); break;
					case Role.Right: Set( 1, i, 1 ); break;
					case Role.Centre: Set( 0, i, h ); Set( 1, i, h ); break;
					case Role.LeftSurround: Set( 0, i, h ); break;
					case Role.RightSurround: Set( 1, i, h ); break;
					case Role.BackCentre: Set( 0, i, 0.5f ); Set( 1, i, 0.5f ); break;
				}
			}

			for ( var o = 0; o < 2; o++ )
			{
				float sum = 0;
				for ( var i = 0; i < inputs; i++ ) sum += m[o * inputs + i];
				if ( sum > 1 )
					for ( var i = 0; i < inputs; i++ ) m[o * inputs + i] /= sum;
			}
			return m;
		}

		// Stereo or more into a wider layout: keep the channels both layouts share by position, front pair first.
		var shared = Math.Min( inputs, outputs );
		if ( inputs == 2 ) shared = 2;
		for ( var c = 0; c < shared; c++ ) Set( c, c, 1 );
		return m;
	}

	enum Role { Left, Right, Centre, Lfe, LeftSurround, RightSurround, BackCentre }

	static Role[] Roles( int channels ) => channels switch
	{
		3 => [Role.Left, Role.Right, Role.Lfe],
		4 => [Role.Left, Role.Right, Role.LeftSurround, Role.RightSurround],
		5 => [Role.Left, Role.Right, Role.Lfe, Role.LeftSurround, Role.RightSurround],
		6 => [Role.Left, Role.Right, Role.Centre, Role.Lfe, Role.LeftSurround, Role.RightSurround],
		7 => [Role.Left, Role.Right, Role.Centre, Role.Lfe, Role.BackCentre, Role.LeftSurround, Role.RightSurround],
		8 => [Role.Left, Role.Right, Role.Centre, Role.Lfe, Role.LeftSurround, Role.RightSurround, Role.LeftSurround, Role.RightSurround],
		_ => Enumerable.Range( 0, channels ).Select( c => c % 2 == 0 ? Role.Left : Role.Right ).ToArray(),
	};
}

using System.Buffers.Binary;
using System.Text;

namespace Frtbox.Audio.Tests;

public static class Fixtures
{
	public static string Path( string name ) => System.IO.Path.Combine( AppContext.BaseDirectory, "Fixtures", name );

	public static byte[] Read( string name ) => File.ReadAllBytes( Path( name ) );

	// The signal the committed fixture files encode
	public static float[] Tone( int rate, int frames, float amplitude, params double[] freqs )
	{
		var channels = freqs.Length;
		var s = new float[frames * channels];
		for ( var i = 0; i < frames; i++ )
			for ( var c = 0; c < channels; c++ )
				s[i * channels + c] = (float)(amplitude * Math.Sin( 2 * Math.PI * freqs[c] * i / rate ));
		return s;
	}

	public static float[] Channel( float[] interleaved, int channels, int channel )
	{
		var r = new float[interleaved.Length / channels];
		for ( var i = 0; i < r.Length; i++ ) r[i] = interleaved[i * channels + channel];
		return r;
	}

	public static double Snr( ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, int start = 0, int length = -1 )
	{
		if ( length < 0 ) length = Math.Min( expected.Length, actual.Length ) - start;
		double signal = 0, error = 0;
		for ( var i = start; i < start + length; i++ )
		{
			signal += expected[i] * (double)expected[i];
			var d = expected[i] - (double)actual[i];
			error += d * d;
		}
		return error == 0 ? double.PositiveInfinity : 10 * Math.Log10( signal / error );
	}

	public enum WavSample { U8, S16, S24, S32, F32, F64 }

	public static byte[] Wav( float[] samples, int channels, int rate, WavSample format, bool extensible = false, params byte[][] extraChunks )
	{
		var bytes = format switch { WavSample.U8 => 1, WavSample.S16 => 2, WavSample.S24 => 3, WavSample.S32 or WavSample.F32 => 4, _ => 8 };
		var isFloat = format is WavSample.F32 or WavSample.F64;
		var data = new byte[samples.Length * bytes];
		for ( var i = 0; i < samples.Length; i++ )
		{
			var s = Math.Clamp( samples[i], -1f, 1f );
			var d = data.AsSpan( i * bytes );
			switch ( format )
			{
				case WavSample.U8: d[0] = (byte)Math.Clamp( (int)Math.Round( s * 128 ) + 128, 0, 255 ); break;
				case WavSample.S16: BinaryPrimitives.WriteInt16LittleEndian( d, (short)Math.Clamp( (int)Math.Round( s * 32768 ), short.MinValue, short.MaxValue ) ); break;
				case WavSample.S24:
					{
						var v = Math.Clamp( (int)Math.Round( s * 8388608.0 ), -8388608, 8388607 );
						d[0] = (byte)v; d[1] = (byte)(v >> 8); d[2] = (byte)(v >> 16);
						break;
					}
				case WavSample.S32: BinaryPrimitives.WriteInt32LittleEndian( d, (int)Math.Clamp( Math.Round( s * 2147483648.0 ), int.MinValue, int.MaxValue ) ); break;
				case WavSample.F32: BinaryPrimitives.WriteSingleLittleEndian( d, samples[i] ); break;
				case WavSample.F64: BinaryPrimitives.WriteDoubleLittleEndian( d, samples[i] ); break;
			}
		}

		var tag = (ushort)(isFloat ? 3 : 1);
		using var fmt = new MemoryStream();
		using var w = new BinaryWriter( fmt );
		w.Write( extensible ? (ushort)0xFFFE : tag );
		w.Write( (ushort)channels );
		w.Write( rate );
		w.Write( rate * channels * bytes );
		w.Write( (ushort)(channels * bytes) );
		w.Write( (ushort)(bytes * 8) );
		if ( extensible )
		{
			w.Write( (ushort)22 );
			w.Write( (ushort)(bytes * 8) );
			w.Write( channels == 2 ? 3 : 4 );
			w.Write( tag );
			w.Write( new byte[] { 0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 } );
		}

		return Riff( [Chunk( "fmt ", fmt.ToArray() ), Chunk( "data", data ), .. extraChunks] );
	}

	public static byte[] Riff( byte[][] chunks )
	{
		var body = chunks.SelectMany( c => c ).ToArray();
		var file = new byte[12 + body.Length];
		"RIFF"u8.CopyTo( file );
		BinaryPrimitives.WriteUInt32LittleEndian( file.AsSpan( 4 ), (uint)(4 + body.Length) );
		"WAVE"u8.CopyTo( file.AsSpan( 8 ) );
		body.CopyTo( file, 12 );
		return file;
	}

	public static byte[] Chunk( string id, byte[] body )
	{
		var c = new byte[8 + body.Length + (body.Length & 1)];
		Encoding.ASCII.GetBytes( id ).CopyTo( c, 0 );
		BinaryPrimitives.WriteUInt32LittleEndian( c.AsSpan( 4 ), (uint)body.Length );
		body.CopyTo( c, 8 );
		return c;
	}
}

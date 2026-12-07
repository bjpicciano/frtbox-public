using System.Numerics;
using System.Runtime.InteropServices;

namespace Frtbox.Audio;

public static class MixFormat
{
	// Sandbox.Audio.AudioEngine.SamplingRate
	public const int SampleRate = 44100;

	// Sandbox.Audio.AudioEngine.MixBufferSize
	public const int BufferFrames = 512;

	// Sandbox.Audio.MultiChannelBuffer
	public const int MaxChannels = 8;

	public const double BufferSeconds = (double)BufferFrames / SampleRate;
}

// 64-byte aligned unmanaged memory, so the pointer can be handed to managed code as native CAudioMixBuffer::m_flData was.
public sealed unsafe class MixBuffer : IDisposable
{
	const int Frames = MixFormat.BufferFrames;

	float* _data;
	readonly bool _owned;

	public MixBuffer()
	{
		_data = (float*)NativeMemory.AlignedAlloc( Frames * sizeof( float ), 64 );
		NativeMemory.Clear( _data, Frames * sizeof( float ) );
		_owned = true;
	}

	internal MixBuffer( float* view )
	{
		_data = view;
	}

	~MixBuffer()
	{
		if ( _owned && _data != null ) NativeMemory.AlignedFree( _data );
	}

	// Valid until Dispose (or the owning set's).
	public float* Data => _data;

	public Span<float> Samples => new( _data, Frames );

	public void Dispose()
	{
		if ( _owned && _data != null )
		{
			NativeMemory.AlignedFree( _data );
			GC.SuppressFinalize( this );
		}
		_data = null;
	}

	internal void Detach() => _data = null;

	public void Silence() => Samples.Clear();

	public float AbsLevel()
	{
		float max = 0;
		foreach ( var s in Samples ) max = MathF.Max( max, MathF.Abs( s ) );
		return max;
	}

	public float AverageLevel()
	{
		float sum = 0;
		foreach ( var s in Samples ) sum += MathF.Abs( s );
		return sum / Frames;
	}

	public void Ramp( float start, float end ) => MixOps.Ramp( Samples, start, end );

	public void CopyFrom( MixBuffer other ) => other.Samples.CopyTo( Samples );

	public void Mix( MixBuffer other, float scale ) => MixOps.AddScaled( Samples, other.Samples, scale );

	public void MixRamp( MixBuffer other, float scaleStart, float scaleEnd ) => MixOps.AddRamped( Samples, other.Samples, scaleStart, scaleEnd );
}

public sealed unsafe class MixBufferSet : IDisposable
{
	const int Frames = MixFormat.BufferFrames;

	float* _data;
	readonly MixBuffer[] _buffers;

	public MixBufferSet( int channels )
	{
		if ( channels is < 1 or > MixFormat.MaxChannels ) throw new ArgumentOutOfRangeException( nameof( channels ) );
		ChannelCount = channels;
		var bytes = (nuint)(MixFormat.MaxChannels * Frames * sizeof( float ));
		_data = (float*)NativeMemory.AlignedAlloc( bytes, 64 );
		NativeMemory.Clear( _data, bytes );
		_buffers = new MixBuffer[MixFormat.MaxChannels];
		for ( var i = 0; i < _buffers.Length; i++ ) _buffers[i] = new MixBuffer( _data + i * Frames );
	}

	~MixBufferSet()
	{
		if ( _data != null ) NativeMemory.AlignedFree( _data );
	}

	public int ChannelCount { get; }

	// All MaxChannels exist, as in native; only the first ChannelCount carry signal.
	public MixBuffer GetBuffer( int index ) => _buffers[index];

	public Span<float> Channel( int index ) => new( _data + index * Frames, Frames );

	public float* ChannelPointer( int index ) => _data + index * Frames;

	public void Silence()
	{
		for ( var i = 0; i < ChannelCount; i++ ) Channel( i ).Clear();
	}

	public void Dispose()
	{
		if ( _data == null ) return;
		foreach ( var b in _buffers ) b.Detach();
		NativeMemory.AlignedFree( _data );
		_data = null;
		GC.SuppressFinalize( this );
	}
}

public static class MixOps
{
	public static void AddScaled( Span<float> dst, ReadOnlySpan<float> src, float scale )
	{
		var n = Math.Min( dst.Length, src.Length );
		var i = 0;
		if ( Vector.IsHardwareAccelerated )
		{
			var vs = new Vector<float>( scale );
			var dv = MemoryMarshal.Cast<float, Vector<float>>( dst[..n] );
			var sv = MemoryMarshal.Cast<float, Vector<float>>( src[..n] );
			for ( var v = 0; v < dv.Length; v++ ) dv[v] += sv[v] * vs;
			i = dv.Length * Vector<float>.Count;
		}
		for ( ; i < n; i++ ) dst[i] += src[i] * scale;
	}

	public static void Scale( Span<float> dst, float scale )
	{
		var i = 0;
		if ( Vector.IsHardwareAccelerated )
		{
			var vs = new Vector<float>( scale );
			var dv = MemoryMarshal.Cast<float, Vector<float>>( dst );
			for ( var v = 0; v < dv.Length; v++ ) dv[v] *= vs;
			i = dv.Length * Vector<float>.Count;
		}
		for ( ; i < dst.Length; i++ ) dst[i] *= scale;
	}

	public static void Ramp( Span<float> dst, float start, float end )
	{
		if ( start == end ) { Scale( dst, start ); return; }
		var step = dst.Length > 1 ? (end - start) / (dst.Length - 1) : 0;
		for ( var i = 0; i < dst.Length; i++ ) dst[i] *= start + step * i;
	}

	public static void AddRamped( Span<float> dst, ReadOnlySpan<float> src, float start, float end )
	{
		if ( start == end ) { AddScaled( dst, src, start ); return; }
		var n = Math.Min( dst.Length, src.Length );
		var step = n > 1 ? (end - start) / (n - 1) : 0;
		for ( var i = 0; i < n; i++ ) dst[i] += src[i] * (start + step * i);
	}

	public static void Interleave( ReadOnlySpan<float> planar, int channels, int frames, int stride, Span<float> dst )
	{
		if ( channels == 2 )
		{
			var l = planar.Slice( 0, frames );
			var r = planar.Slice( stride, frames );
			for ( var i = 0; i < frames; i++ ) { dst[2 * i] = l[i]; dst[2 * i + 1] = r[i]; }
			return;
		}
		for ( var c = 0; c < channels; c++ )
		{
			var ch = planar.Slice( c * stride, frames );
			for ( var i = 0; i < frames; i++ ) dst[i * channels + c] = ch[i];
		}
	}
}

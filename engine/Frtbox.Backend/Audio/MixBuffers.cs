using System;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed unsafe class MixBuffer : NativeObject, ICAudioMixBuffer
{
	public const int Samples = Frtbox.Audio.MixFormat.BufferFrames;

	readonly bool owned;

	public MixBuffer() : this( new Frtbox.Audio.MixBuffer(), true ) { }

	public MixBuffer( Frtbox.Audio.MixBuffer buffer, bool owned )
	{
		Buffer = buffer;
		this.owned = owned;
	}

	public Frtbox.Audio.MixBuffer Buffer { get; }

	public float* Data => Buffer.Data;

	// The mixing thread may still be writing through the pointer when managed code disposes the buffer
	protected override bool DeferOnFree => true;

	protected override void OnFree()
	{
		if ( owned ) Buffer.Dispose();
		base.OnFree();
	}

	IntPtr ICAudioMixBuffer.GetDataPointer() => (IntPtr)Buffer.Data;
	void ICAudioMixBuffer.Dispose() { }

	void ICAudioMixBuffer.Silence() => Buffer.Silence();
	float ICAudioMixBuffer.AbsLevel() => Buffer.AbsLevel();
	float ICAudioMixBuffer.AvergeLevel() => Buffer.AverageLevel();
	void ICAudioMixBuffer.Ramp( float start, float end ) => Buffer.Ramp( start, end );

	void ICAudioMixBuffer.CopyFrom( ICAudioMixBuffer other )
	{
		if ( other is MixBuffer m ) Buffer.CopyFrom( m.Buffer );
	}

	void ICAudioMixBuffer.Mix( ICAudioMixBuffer other, float scale )
	{
		if ( other is MixBuffer m ) Buffer.Mix( m.Buffer, scale );
	}

	void ICAudioMixBuffer.MixRamp( ICAudioMixBuffer other, float start, float end )
	{
		if ( other is MixBuffer m ) Buffer.MixRamp( m.Buffer, start, end );
	}

	sealed class Factory : ICAudioMixBufferStatic
	{
		ICAudioMixBuffer ICAudioMixBufferStatic.Create() => new MixBuffer();
	}
}

internal sealed class MixDeviceBuffers : NativeObject, ICAudioMixDeviceBuffers
{
	readonly MixBuffer[] views = new MixBuffer[Frtbox.Audio.MixFormat.MaxChannels];

	public MixDeviceBuffers( int channels )
	{
		Set = new Frtbox.Audio.MixBufferSet( Math.Clamp( channels, 1, Frtbox.Audio.MixFormat.MaxChannels ) );
	}

	public Frtbox.Audio.MixBufferSet Set { get; }

	ICAudioMixBuffer ICAudioMixDeviceBuffers.GetBuffer( int i )
	{
		if ( (uint)i >= (uint)views.Length ) return null;
		lock ( views )
		{
			return views[i] ??= new MixBuffer( Set.GetBuffer( i ), owned: false );
		}
	}

	void ICAudioMixDeviceBuffers.Destroy() { }

	protected override bool DeferOnFree => true;

	protected override void OnFree()
	{
		lock ( views )
		{
			foreach ( var b in views ) b?.Free();
		}
		Set.Dispose();
		base.OnFree();
	}

	public static Frtbox.Audio.MixBufferSet Of( ICAudioMixDeviceBuffers buffers ) => (buffers as MixDeviceBuffers)?.Set;

	sealed class Factory : ICAudioMixDeviceBuffersStatic
	{
		ICAudioMixDeviceBuffers ICAudioMixDeviceBuffersStatic.Create( int channels ) => new MixDeviceBuffers( channels );
	}
}

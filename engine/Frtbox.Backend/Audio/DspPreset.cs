using System;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Audio;

internal sealed unsafe class DspPreset( string name ) : NativeObject, IDspPreset
{
	readonly Frtbox.Audio.Dsp.DspPreset preset = new( name ?? "" );

	void IDspPreset.Dispose() { }

	void IDspPreset.AddProcessor( int type, float* parameters, uint count )
	{
		if ( preset.IsSealed ) return;
		preset.AddProcessor( type, parameters == null ? ReadOnlySpan<float>.Empty : new ReadOnlySpan<float>( parameters, (int)Math.Min( count, 1024u ) ) );
	}

	void IDspPreset.FinishBuilding() => preset.FinishBuilding();

	IDspInstance IDspPreset.Instantiate( int channels ) => new DspInstance( preset.Instantiate( Math.Clamp( channels, 1, Frtbox.Audio.MixFormat.MaxChannels ) ) );

	sealed class Factory : IDspPresetStatic
	{
		IDspPreset IDspPresetStatic.Create( string name ) => new DspPreset( name );
	}
}

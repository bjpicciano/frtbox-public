using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Frtbox.Assets.Paths;
using Frtbox.Audio;
using Frtbox.Audio.Decoding;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Resources;

namespace Frtbox.Backend.Audio;

// Never reads a compiled _c file; one table entry per name for the process's life, as native's precache did.
internal sealed class SoundSystem : Ig_pSoundSystemStatic, IBackendModule
{
	static readonly Dictionary<string, SfxTable> table = new( StringComparer.OrdinalIgnoreCase );
	// Names whose absence is already logged: once per process, as a name with no source is asked again and loads once its file appears
	static readonly HashSet<string> missing = new( StringComparer.OrdinalIgnoreCase );

	static readonly Lazy<SdlAudioSystem> sdl = new( () => SdlAudioSystem.Open(), LazyThreadSafetyMode.ExecutionAndPublication );

	internal static SdlAudioSystem Sdl => sdl.Value;

	static SdlAudioOutput SdlOutput => AudioDevice.Current as SdlAudioOutput;

	static IReadOnlyList<AudioDeviceInfo> Devices()
	{
		if ( SdlOutput is null ) return [];
		try { return Sdl.PlaybackDevices(); }
		catch ( AudioDeviceException ) { return []; }
	}

	static string Key( string name ) => AssetPath.Normalize( name ?? "" );

	void IBackendModule.Initialize() => ResourceReloads.SourcesChanged += Reload;

	static void Reload( IReadOnlySet<string> files )
	{
		List<(string Key, SfxTable Sfx)> stale = null;
		lock ( table )
		{
			foreach ( var (key, sfx) in table )
			{
				if ( sfx.Source.Status == SoundSourceStatus.Loading ) continue;
				var file = ResourceRoots.Resolve( key );
				if ( file is null ) continue;
				file = Path.GetFullPath( file );
				if ( files.Contains( file ) || files.Contains( file + ".meta" ) ) (stale ??= []).Add( (key, sfx) );
			}
		}
		if ( stale is null ) return;

		foreach ( var (key, sfx) in stale )
		{
			Sandbox.SoundFile.Loaded.TryGetValue( key, out var managed );
			managed?.OnReloadInternal();
			sfx.Reload();
			managed?.OnReloadedInternal();
			Runtime.Diagnostic( $"audio: reloaded {key}" );
		}
	}

	ICSfxTable Ig_pSoundSystemStatic.PrecacheSound( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) ) return null;
		var key = Key( name );
		SfxTable sfx;
		lock ( table )
		{
			if ( table.TryGetValue( key, out sfx ) ) return sfx;

			// Not remembered: a name with no source file is asked again, so one that appears later loads then
			if ( ResourceRoots.Resolve( key ) is null )
			{
				// Mostly Facepunch's stock surface sounds, which aren't in the tree: an engine diagnostic, not the game's
				if ( missing.Add( key ) ) Runtime.Diagnostic( $"audio: no source file for sound {key}" );
				return null;
			}

			sfx = new SfxTable( SoundSource.CreatePending( key ), source => Load( source, key ) );
			table[key] = sfx;
		}

		return sfx;
	}

	static void Load( SoundSource source, string name )
	{
		try
		{
			var file = ResourceRoots.Resolve( name );
			if ( file is null )
			{
				source.Fail( $"no source file for {name}" );
				Runtime.Log( $"audio: {name} was removed before it loaded" );
				return;
			}

			var bytes = File.ReadAllBytes( file );
			var meta = File.Exists( file + ".meta" ) ? File.ReadAllText( file + ".meta" ) : null;
			source.LoadWithMeta( bytes, meta );
			if ( source.FailedResourceLoad ) Runtime.Log( $"audio: can't load {name}: {source.Error}" );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			source.Fail( e.Message );
			Runtime.Log( $"audio: can't read {name}: {e.Message}" );
		}
	}

	ICSfxTable Ig_pSoundSystemStatic.CreateSound( string name, int channels, int rate, int format, int sampleCount, float duration, int loopStart, int loopEnd, IntPtr data, int dataSize )
	{
		if ( data == IntPtr.Zero || dataSize <= 0 || channels < 1 || rate <= 0 ) return null;
		SoundSource source;
		try
		{
			ReadOnlySpan<byte> bytes;
			unsafe { bytes = new ReadOnlySpan<byte>( (void*)data, dataSize ); }
			source = SoundSource.FromEngineData( name ?? "", channels, rate, (EngineSoundFormat)format, sampleCount, loopStart, loopEnd, bytes );
		}
		catch ( Exception e ) when ( e is ArgumentException or AudioFormatException )
		{
			Runtime.Log( $"audio: can't create sound {name}: {e.Message}" );
			return null;
		}

		var sfx = new SfxTable( source );
		if ( !string.IsNullOrEmpty( name ) )
			lock ( table ) table[Key( name )] = sfx;
		return sfx;
	}

	void Ig_pSoundSystemStatic.PreloadSound( ICSfxTable sfx ) => (sfx as SfxTable)?.Preload();

	int Ig_pSoundSystemStatic.GetNumAudioDevices() => Devices().Count;

	NativeEngine.AudioDeviceDesc Ig_pSoundSystemStatic.GetAudioDeviceDesc( int index )
	{
		var devices = Devices();
		return (uint)index < (uint)devices.Count
			? new NativeEngine.AudioDeviceDesc { IsAvailable = devices[index].IsAvailable, IsDefault = devices[index].IsDefault }
			: default;
	}

	string Ig_pSoundSystemStatic.GetAudioDeviceId( int index )
	{
		var devices = Devices();
		return (uint)index < (uint)devices.Count ? devices[index].Id : "";
	}

	string Ig_pSoundSystemStatic.GetAudioDeviceName( int index )
	{
		var devices = Devices();
		return (uint)index < (uint)devices.Count ? devices[index].Name : "";
	}

	string Ig_pSoundSystemStatic.GetActiveAudioDevice() => SdlOutput?.DeviceId ?? "";

	void Ig_pSoundSystemStatic.SetActiveAudioDevice( string id ) => SdlOutput?.SwitchDevice( id );

	void Ig_pSoundSystemStatic.PlaySoundAtOSLevel( string filename )
	{
		if ( SdlOutput is null || string.IsNullOrEmpty( filename ) || !File.Exists( filename ) ) return;
		try
		{
			Sdl.PlayOneShot( File.ReadAllBytes( filename ) );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or AudioDeviceException )
		{
			Runtime.Log( $"audio: can't play {filename}: {e.Message}" );
		}
	}
}

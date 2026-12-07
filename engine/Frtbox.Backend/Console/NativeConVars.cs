using System;
using System.Collections.Generic;
using System.Globalization;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Core;

// Not Frtbox.Backend.Console: that would hide System.Console from all backend code
namespace Frtbox.Backend.ConVars;

internal sealed class NativeConVar( string name, string help, string value, ConVarFlags_t flags, int ceiling = 0 ) : NativeObject, IConVar
{
	readonly string defaultValue = value;
	string current = value;

	string IConVar.GetName() => name;
	string IConVar.GetHelpText() => help;
	ConVarFlags_t IConVar.GetFlags() => flags;
	string IConVar.GetDefault() => defaultValue;
	string IConVar.GetString() => ceiling > 0 ? Int().ToString( CultureInfo.InvariantCulture ) : current;
	int IConVar.GetInt() => Int();

	int Int()
	{
		var value = int.TryParse( current, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i ) ? i
			: float.TryParse( current, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? (int)f : 0;
		return ceiling > 0 && (value <= 0 || value > ceiling) ? ceiling : value;
	}
	void IConVar.SetValue( string v ) => Set( v ?? "" );
	void IConVar.SetValue( float v ) => Set( v.ToString( CultureInfo.InvariantCulture ) );
	void IConVar.SetValue( int v ) => Set( v.ToString( CultureInfo.InvariantCulture ) );
	void IConVar.Revert() => Set( defaultValue );

	void Set( string value )
	{
		if ( value == current ) return;
		current = value;
		ManagedCall.ConVarSystem.OnNativeConVarChanged();
	}
	bool IConVar.HasMin() => false;
	bool IConVar.HasMax() => false;
	float IConVar.GetMinValue() => 0;
	float IConVar.GetMaxValue() => 0;
}

internal sealed class NativeConVars : IBackendModule
{
	public void Initialize()
	{
		Engine.Initialized += Register;
	}

	static void Register()
	{
		Engine.Initialized -= Register;
		// A process started with FRTBOX_FPS_MAX renders no faster than that, whatever is set
		var ceiling = int.TryParse( System.Environment.GetEnvironmentVariable( "FRTBOX_FPS_MAX" ), out var cap ) && cap > 0 ? cap : 0;
		Add( "fps_max", "Frame rate cap; 0 for none", "0", ConVarFlags_t.FCVAR_ARCHIVE, ceiling );
		Add( "fps_max_menu", "Frame rate cap while the main menu shows; 0 for none", "0", ConVarFlags_t.FCVAR_ARCHIVE, ceiling );
		Add( "fps_max_inactive", "Frame rate cap while the game is not the active app; 0 for none", "100", ConVarFlags_t.FCVAR_ARCHIVE, ceiling );
		Add( "r_3d_skybox", "Render the 3D skybox", "1", default );
		// FSR3 and DLSS need the vendors' closed library, which is never loaded: asked for, the upscaler falls back to none
		Add( "r_upscaling", "Upscaler: 0 off, 1 stretch, 2 FSR1, 3 FSR3, 4 DLSS", "0", ConVarFlags_t.FCVAR_ARCHIVE );
		Add( "r_render_scale", "Scene render scale under the upscaler, 0.4 to 1", "1", ConVarFlags_t.FCVAR_ARCHIVE );
		Add( "r_fsr_rcas_sharpness", "FSR1 sharpening, 0 to 1", "0.25", ConVarFlags_t.FCVAR_ARCHIVE );
		Add( "r_fsr3_quality", "FSR3 quality preset", "1", ConVarFlags_t.FCVAR_ARCHIVE );
		Add( "r_fsr3_sharpness", "FSR3 sharpening, 0 to 1", "0.5", ConVarFlags_t.FCVAR_ARCHIVE );
		Add( "r_dlss_quality", "DLSS quality preset", "1", ConVarFlags_t.FCVAR_ARCHIVE );
		// What the quality profiles (cfg/quality_profiles.json) set and the renderer reads
		Add( "r_texture_stream_max_resolution", "Largest side of a streamed texture's mips; -1 for any", "-1", default );
		Add( "r_texture_stream_resolution_bias_min", "Smallest streamed texture resolution scale", "1.0", default );
		Add( "r_enable_volume_fog", "Render volumetric fog", "1", default );
		Add( "volume_fog_width", "Volumetric fog froxels across", "240", default );
		Add( "volume_fog_height", "Volumetric fog froxels down", "160", default );
		Add( "volume_fog_depth", "Volumetric fog froxels deep", "64", default );
		Add( "physics_debug_draw", "Draw physics shapes", "0", default );
		Add( "physics_debug_draw_contacts", "Draw physics contacts", "0", default );
		Add( "physics_debug_draw_joints", "Draw physics joints", "0", default );
		Add( "physics_debug_draw_mass", "Draw physics bodies' mass", "0", default );
		Add( "physics_debug_draw_bounds", "Draw physics bounds", "0", default );
	}

	static readonly Dictionary<string, IConVar> all = new( StringComparer.OrdinalIgnoreCase );

	// For a backend that reads one of these itself
	internal static int Int( string name ) => all.TryGetValue( name, out var convar ) ? convar.GetInt() : 0;

	static void Add( string name, string help, string value, ConVarFlags_t flags, int ceiling = 0 )
	{
		var convar = new NativeConVar( name, help, value, flags, ceiling );
		all[name] = convar;
		ManagedCall.ConVarSystem.RegisterNativeVar( convar );
	}
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Frtbox.Backend.Bindings;
using Sandbox;
using Sandbox.Animation;

namespace Frtbox.Backend.Animation.Graph2;

internal sealed unsafe class GraphController( GraphInstance instance ) : NativeObject, IAnimationGraph2Controller
{
	public GraphInstance Instance { get; } = instance;

	readonly Dictionary<string, bool> dispatched = new( StringComparer.OrdinalIgnoreCase );

	static string Name( StringToken token ) => StringToken.GetValue( token.Value ) ?? "";
	int Index( StringToken name ) => Instance.Parameters.IndexOf( Name( name ) );

	int IAnimationGraph2Controller.GetControlParameterIndex( StringToken name ) => Index( name );
	GraphValueKind IAnimationGraph2Controller.GetControlParameterType( int i ) => Instance.Parameters.Kind( i );
	uint IAnimationGraph2Controller.GetControlParameterIDHash( int i ) => Instance.Parameters.Kind( i ) == GraphValueKind.Id ? StringToken.FindOrCreate( Instance.Parameters.Id( i ) ) : 0;

	bool IAnimationGraph2Controller.SetParamFloat( StringToken name, float value ) => Instance.Parameters.SetFloat( Index( name ), value );
	bool IAnimationGraph2Controller.SetParamBool( StringToken name, bool value ) => Instance.Parameters.SetBool( Index( name ), value );
	bool IAnimationGraph2Controller.SetParamID( StringToken name, StringToken value ) => Instance.Parameters.SetId( Index( name ), Name( value ) );
	bool IAnimationGraph2Controller.SetParamVector( StringToken name, Vector3 value ) => Instance.Parameters.SetVector( Index( name ), value );
	bool IAnimationGraph2Controller.SetParamTarget( StringToken name, Transform value, bool isSet, bool isBoneTarget, StringToken boneID ) => Instance.Parameters.SetTarget( Index( name ), value, isSet );

	float IAnimationGraph2Controller.GetParamFloat( StringToken name ) => Instance.Parameters.Float( Index( name ) );
	bool IAnimationGraph2Controller.GetParamBool( StringToken name ) => Instance.Parameters.Bool( Index( name ) );
	Vector3 IAnimationGraph2Controller.GetParamVector( StringToken name ) => Instance.Parameters.Vector( Index( name ) );
	bool IAnimationGraph2Controller.GetParamTarget( StringToken name, out Transform value ) => Instance.Parameters.TryTarget( Index( name ), out value );

	void IAnimationGraph2Controller.ResetControlParameters() => Instance.Parameters.Reset();

	bool IAnimationGraph2Controller.ResetControlParameter( StringToken name )
	{
		var i = Index( name );
		if ( i < 0 ) return false;
		Instance.Parameters.Reset( i );
		return true;
	}

	bool IAnimationGraph2Controller.TriggerParamBool( StringToken name ) => Instance.Parameters.Trigger( Index( name ) );
	bool IAnimationGraph2Controller.IsParamBoolTriggerPending( StringToken name ) => Instance.Parameters.TriggerPending( Index( name ) );

	bool IAnimationGraph2Controller.IsTagActive( StringToken tag ) => Instance.Tags.Contains( Name( tag ) );
	string IAnimationGraph2Controller.GetDebugIDName( StringToken id ) => Name( id );

	bool IAnimationGraph2Controller.HasExternalGraphSlot( StringToken slot ) => Instance.Definition.ExternalSlots.Contains( Name( slot ), StringComparer.OrdinalIgnoreCase );
	bool IAnimationGraph2Controller.IsExternalGraphSlotConnected( StringToken slot ) => Instance.External.ContainsKey( Name( slot ) );

	bool IAnimationGraph2Controller.ConnectExternalGraph( StringToken slot, IHAnimGraph2 graph )
	{
		var name = Name( slot );
		if ( graph is not GraphResource resource || !Instance.Definition.ExternalSlots.Contains( name, StringComparer.OrdinalIgnoreCase ) ) return false;
		Instance.External[name] = new GraphInstance( resource.Definition, Instance.Model, Instance.Clips );
		return true;
	}

	bool IAnimationGraph2Controller.DisconnectExternalGraph( StringToken slot ) => Instance.External.Remove( Name( slot ) );

	// callback: void( const char* tag, int status ), status 1 started, 2 ended
	public void DispatchTags( IntPtr callback )
	{
		if ( callback == IntPtr.Zero ) return;
		var call = (delegate* unmanaged[Stdcall]<IntPtr, int, void>)callback;

		foreach ( var tag in Instance.Tags )
			if ( dispatched.TryAdd( tag, true ) ) call( Utf8( tag ), 1 );

		List<string> ended = null;
		foreach ( var tag in dispatched.Keys )
			if ( !Instance.Tags.Contains( tag ) ) ( ended ??= [] ).Add( tag );

		if ( ended is null ) return;
		foreach ( var tag in ended )
		{
			dispatched.Remove( tag );
			call( Utf8( tag ), 2 );
		}
	}

	static readonly ConcurrentDictionary<string, IntPtr> utf8 = new( StringComparer.Ordinal );

	// Lives as long as the process: managed caches the strings it reads by pointer
	static IntPtr Utf8( string text ) => utf8.GetOrAdd( text, static t => Marshal.StringToCoTaskMemUTF8( t ) );
}

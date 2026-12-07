using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Frtbox.Assets.KeyValues;
using Frtbox.Backend.Bindings;
using NativeEngine;
using Sandbox;

namespace Frtbox.Backend.Resources;

internal sealed class KeyValues3Node : NativeObject, IKeyValues3
{
	KeyValues3Type_t type = KeyValues3Type_t.KEYVALUES3_TYPE_NULL;
	bool boolean;
	long integer;
	ulong unsigned;
	double number;
	string text;
	List<KeyValues3Node> items;
	List<(string Name, KeyValues3Node Value)> members;

	public KeyValues3Type_t Type => type;

	void Clear()
	{
		foreach ( var c in Children() ) c.Free();
		items = null;
		members = null;
		text = null;
	}

	IEnumerable<KeyValues3Node> Children() => (IEnumerable<KeyValues3Node>)items ?? members?.Select( m => m.Value ) ?? [];

	protected override void OnFree()
	{
		foreach ( var c in Children() ) c.Free();
		base.OnFree();
	}

	public void SetBool( bool v ) { Clear(); type = KeyValues3Type_t.KEYVALUES3_TYPE_BOOL; boolean = v; }
	public void SetInt( long v ) { Clear(); type = KeyValues3Type_t.KEYVALUES3_TYPE_INT64; integer = v; }
	public void SetDouble( double v ) { Clear(); type = KeyValues3Type_t.KEYVALUES3_TYPE_DOUBLE; number = v; }
	public void SetString( string v ) { Clear(); type = KeyValues3Type_t.KEYVALUES3_TYPE_STRING; text = v ?? ""; }
	public void SetArray() { Clear(); type = KeyValues3Type_t.KEYVALUES3_TYPE_ARRAY; items = []; }
	public void SetTable() { Clear(); type = KeyValues3Type_t.KEYVALUES3_TYPE_TABLE; members = []; }

	public KeyValues3Node Add()
	{
		if ( type != KeyValues3Type_t.KEYVALUES3_TYPE_ARRAY ) SetArray();
		var child = new KeyValues3Node();
		items.Add( child );
		return child;
	}

	public KeyValues3Node Member( string name, bool create )
	{
		if ( members is not null )
			foreach ( var (n, v) in members )
				if ( string.Equals( n, name, StringComparison.Ordinal ) ) return v;
		if ( !create ) return null;
		if ( type != KeyValues3Type_t.KEYVALUES3_TYPE_TABLE ) SetTable();
		var child = new KeyValues3Node();
		members.Add( (name ?? "", child) );
		return child;
	}

	double Number => type switch
	{
		KeyValues3Type_t.KEYVALUES3_TYPE_BOOL => boolean ? 1 : 0,
		KeyValues3Type_t.KEYVALUES3_TYPE_INT64 => integer,
		KeyValues3Type_t.KEYVALUES3_TYPE_UINT64 => unsigned,
		KeyValues3Type_t.KEYVALUES3_TYPE_DOUBLE => number,
		KeyValues3Type_t.KEYVALUES3_TYPE_STRING => double.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d ) ? d : 0,
		_ => 0,
	};

	string Text => type switch
	{
		KeyValues3Type_t.KEYVALUES3_TYPE_STRING => text,
		KeyValues3Type_t.KEYVALUES3_TYPE_BOOL => boolean ? "true" : "false",
		KeyValues3Type_t.KEYVALUES3_TYPE_INT64 => integer.ToString( CultureInfo.InvariantCulture ),
		KeyValues3Type_t.KEYVALUES3_TYPE_UINT64 => unsigned.ToString( CultureInfo.InvariantCulture ),
		KeyValues3Type_t.KEYVALUES3_TYPE_DOUBLE => number.ToString( "R", CultureInfo.InvariantCulture ),
		_ => "",
	};

	float Component( int i ) => items is not null && i < items.Count ? (float)items[i].Number : 0;

	void IKeyValues3.DeleteThis() { }
	void IKeyValues3.CopyFrom( IKeyValues3 other ) { if ( other is KeyValues3Node o ) CopyFrom( o ); }

	public void CopyFrom( KeyValues3Node o )
	{
		Clear();
		type = o.type; boolean = o.boolean; integer = o.integer; unsigned = o.unsigned; number = o.number; text = o.text;
		if ( o.items is not null ) items = [.. o.items.Select( c => { var n = new KeyValues3Node(); n.CopyFrom( c ); return n; } )];
		if ( o.members is not null ) members = [.. o.members.Select( m => { var n = new KeyValues3Node(); n.CopyFrom( m.Value ); return (m.Name, n); } )];
	}

	bool IKeyValues3.IsArray() => type == KeyValues3Type_t.KEYVALUES3_TYPE_ARRAY;
	bool IKeyValues3.IsTable() => type == KeyValues3Type_t.KEYVALUES3_TYPE_TABLE;
	KeyValues3Type_t IKeyValues3.GetType_Native() => type;
	bool IKeyValues3.GetValueBool() => type == KeyValues3Type_t.KEYVALUES3_TYPE_BOOL ? boolean : Number != 0;
	int IKeyValues3.GetValueInt() => (int)Number;
	long IKeyValues3.GetValueInt64() => type == KeyValues3Type_t.KEYVALUES3_TYPE_INT64 ? integer : (long)Number;
	ulong IKeyValues3.GetValueUint64() => type == KeyValues3Type_t.KEYVALUES3_TYPE_UINT64 ? unsigned : (ulong)Math.Max( 0, Number );
	float IKeyValues3.GetValueFloat() => (float)Number;
	double IKeyValues3.GetValueDouble() => Number;
	string IKeyValues3.GetValueString() => Text;
	Vector3 IKeyValues3.GetValueVector() => new( Component( 0 ), Component( 1 ), Component( 2 ) );
	Color32 IKeyValues3.GetValueColor() => new( (byte)Component( 0 ), (byte)Component( 1 ), (byte)Component( 2 ), items is { Count: > 3 } ? (byte)Component( 3 ) : (byte)255 );
	void IKeyValues3.SetValueBool( bool o ) => SetBool( o );
	void IKeyValues3.SetValueString( string o ) => SetString( o );
	void IKeyValues3.SetValueResourceString( string o ) => SetString( o );
	void IKeyValues3.SetValueInt( int o ) => SetInt( o );
	void IKeyValues3.SetValueFloat( float o ) => SetDouble( o );
	void IKeyValues3.SetMemberString( string key, string value ) => Member( key, true ).SetString( value );
	void IKeyValues3.SetMemberInt( string key, int value ) => Member( key, true ).SetInt( value );
	void IKeyValues3.SetMemberFloat( string key, float value ) => Member( key, true ).SetDouble( value );
	string IKeyValues3.GetMemberString( string key ) => Member( key, false )?.Text ?? "";
	int IKeyValues3.GetMemberInt( string key, int defaultValue ) => Member( key, false ) is { } m ? (int)m.Number : defaultValue;
	float IKeyValues3.GetMemberFloat( string key, float defaultValue ) => Member( key, false ) is { } m ? (float)m.Number : defaultValue;
	Vector3 IKeyValues3.GetMemberVector( string key, Vector3 defaultValue ) => Member( key, false ) is { } m ? ((IKeyValues3)m).GetValueVector() : defaultValue;
	void IKeyValues3.SetToEmptyArray() => SetArray();
	int IKeyValues3.GetArrayLength() => items?.Count ?? 0;
	IKeyValues3 IKeyValues3.ArrayAddToTail() => Add();
	IKeyValues3 IKeyValues3.GetArrayElement( int i ) => items is not null && i >= 0 && i < items.Count ? items[i] : null;

	void IKeyValues3.ArrayRemoveMultiple( int firstIndex, int count )
	{
		if ( items is null || firstIndex < 0 || count <= 0 || firstIndex >= items.Count ) return;
		count = Math.Min( count, items.Count - firstIndex );
		foreach ( var c in items.GetRange( firstIndex, count ) ) c.Free();
		items.RemoveRange( firstIndex, count );
	}

	IKeyValues3 IKeyValues3.FindMember( string name ) => Member( name, false );
	IKeyValues3 IKeyValues3.FindOrCreateMember( string name ) => Member( name, true );
	void IKeyValues3.SetToEmptyTable() => SetTable();
	int IKeyValues3.GetMemberCount() => members?.Count ?? 0;
	IKeyValues3 IKeyValues3.GetMember( int idx ) => members is not null && idx >= 0 && idx < members.Count ? members[idx].Value : null;
	string IKeyValues3.GetMemberName( int idx ) => members is not null && idx >= 0 && idx < members.Count ? members[idx].Name : null;

	public void Write( Utf8JsonWriter w )
	{
		switch ( type )
		{
			case KeyValues3Type_t.KEYVALUES3_TYPE_BOOL: w.WriteBooleanValue( boolean ); break;
			case KeyValues3Type_t.KEYVALUES3_TYPE_INT64: w.WriteNumberValue( integer ); break;
			case KeyValues3Type_t.KEYVALUES3_TYPE_UINT64: w.WriteNumberValue( unsigned ); break;
			case KeyValues3Type_t.KEYVALUES3_TYPE_DOUBLE: if ( double.IsFinite( number ) ) w.WriteNumberValue( number ); else w.WriteNumberValue( 0 ); break;
			case KeyValues3Type_t.KEYVALUES3_TYPE_STRING: w.WriteStringValue( text ); break;
			case KeyValues3Type_t.KEYVALUES3_TYPE_ARRAY:
				w.WriteStartArray();
				foreach ( var i in items ) i.Write( w );
				w.WriteEndArray();
				break;
			case KeyValues3Type_t.KEYVALUES3_TYPE_TABLE:
				w.WriteStartObject();
				foreach ( var (n, v) in members ) { w.WritePropertyName( n ); v.Write( w ); }
				w.WriteEndObject();
				break;
			default: w.WriteNullValue(); break;
		}
	}

	public KVValue ToKv() => type switch
	{
		KeyValues3Type_t.KEYVALUES3_TYPE_BOOL => new KVBool( boolean ),
		KeyValues3Type_t.KEYVALUES3_TYPE_INT64 => new KVInt( integer ),
		KeyValues3Type_t.KEYVALUES3_TYPE_UINT64 => unsigned <= long.MaxValue ? new KVInt( (long)unsigned ) : new KVDouble( unsigned ),
		KeyValues3Type_t.KEYVALUES3_TYPE_DOUBLE => new KVDouble( number ),
		KeyValues3Type_t.KEYVALUES3_TYPE_STRING => new KVString( text ?? "" ),
		KeyValues3Type_t.KEYVALUES3_TYPE_ARRAY => new KVArray( items.Select( i => i.ToKv() ) ),
		KeyValues3Type_t.KEYVALUES3_TYPE_TABLE => Table(),
		_ => new KVNull(),
	};

	KVObject Table()
	{
		var o = new KVObject();
		foreach ( var (n, v) in members ) o.Add( n, v.ToKv() );
		return o;
	}

	// Native's Save writes KV3's binary encoding, which nothing here reads back (resources load from source); its callers only compare or store the bytes
	public string ToKv3Text() => Kv3Writer.Write( ToKv(), Kv3Header.Generic );

	byte[] IKeyValues3.Save() => Encoding.UTF8.GetBytes( ToKv3Text() );

	bool IKeyValues3.SaveToFile( string filename )
	{
		if ( string.IsNullOrEmpty( filename ) ) return false;
		try
		{
			File.WriteAllText( filename, ToKv3Text() );
			return true;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException ) { return false; }
	}

	public string ToJson()
	{
		using var stream = new MemoryStream();
		using ( var w = new Utf8JsonWriter( stream ) ) Write( w );
		return Encoding.UTF8.GetString( stream.ToArray() );
	}

	public static KeyValues3Node From( JsonElement e )
	{
		var n = new KeyValues3Node();
		switch ( e.ValueKind )
		{
			case JsonValueKind.True or JsonValueKind.False: n.SetBool( e.GetBoolean() ); break;
			case JsonValueKind.Number:
				if ( e.TryGetInt64( out var l ) ) n.SetInt( l ); else n.SetDouble( e.GetDouble() );
				break;
			case JsonValueKind.String: n.SetString( e.GetString() ); break;
			case JsonValueKind.Array:
				n.SetArray();
				foreach ( var c in e.EnumerateArray() ) n.items.Add( From( c ) );
				break;
			case JsonValueKind.Object:
				n.SetTable();
				foreach ( var p in e.EnumerateObject() ) n.members.Add( (p.Name, From( p.Value )) );
				break;
		}
		return n;
	}

	public static KeyValues3Node From( KVValue value )
	{
		var n = new KeyValues3Node();
		switch ( value )
		{
			case KVObject o:
				n.SetTable();
				foreach ( var p in o.Properties ) n.members.Add( (p.Key, From( p.Value )) );
				break;
			case KVArray a:
				n.SetArray();
				foreach ( var i in a.Items ) n.items.Add( From( i ) );
				break;
			case KVBool b: n.SetBool( b.Value ); break;
			case KVInt i: n.SetInt( i.Value ); break;
			case null or KVNull: break;
			default:
				if ( value.Type == KVType.Double && value.TryGetDouble( out var d ) ) n.SetDouble( d );
				else n.SetString( value.AsString() ?? "" );
				break;
		}
		return n;
	}
}

internal sealed class KeyValues3Provider : IKeyValues3Static, IEngineGlueStatic
{
	IKeyValues3 IKeyValues3Static.Create() => new KeyValues3Node();

	string IEngineGlueStatic.KeyValues3ToJson( IKeyValues3 kv ) => kv is KeyValues3Node n ? n.ToJson() : null;

	IKeyValues3 IEngineGlueStatic.LoadKeyValues3( string kvString ) =>
		!string.IsNullOrWhiteSpace( kvString ) && Kv3Reader.TryParse( kvString, out var document, out _ ) && document is not null ? KeyValues3Node.From( document.Root ) : null;

	string IEngineGlueStatic.KeyValuesToJson( string kv )
	{
		if ( string.IsNullOrWhiteSpace( kv ) ) return null;
		KVObject root;
		try { root = KeyValues1Reader.Parse( kv ); }
		catch ( KVParseException ) { return null; }
		if ( root.Properties.FirstOrDefault( p => p.Value is KVObject ) is not { Value: KVObject block } ) return null;

		using var stream = new MemoryStream();
		using ( var w = new Utf8JsonWriter( stream ) ) WriteKeyValues1( w, block );
		return Encoding.UTF8.GetString( stream.ToArray() );
	}

	static void WriteKeyValues1( Utf8JsonWriter w, KVObject block )
	{
		w.WriteStartObject();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var p in block.Properties )
		{
			if ( !seen.Add( p.Key ) ) continue;
			w.WritePropertyName( p.Key );
			if ( p.Value is KVObject child ) WriteKeyValues1( w, child );
			else
			{
				var text = p.Value?.AsString() ?? "";
				if ( LooksIntegral( text ) && long.TryParse( text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l ) ) w.WriteNumberValue( l );
				else if ( LooksDecimal( text ) && double.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d ) && double.IsFinite( d ) ) w.WriteRawValue( text.StartsWith( '.' ) ? "0" + text : text.StartsWith( "-." ) ? "-0" + text[1..] : text );
				else w.WriteStringValue( text );
			}
		}
		w.WriteEndObject();
	}

	// Plain decimal numbers only: "1e5", " 1", "0x10" and "1." stay strings
	static bool LooksIntegral( string s ) => s.Length > 0 && s.Length <= 18 && (s[0] == '-' ? s.Length > 1 && s.Skip( 1 ).All( char.IsAsciiDigit ) : s.All( char.IsAsciiDigit ));
	static bool LooksDecimal( string s )
	{
		var body = s.StartsWith( '-' ) ? s[1..] : s;
		var dot = body.IndexOf( '.' );
		return dot >= 0 && dot < body.Length - 1 && body.Remove( dot, 1 ).All( char.IsAsciiDigit ) && body.Length > 1;
	}

	IKeyValues3 IEngineGlueStatic.JsonToKeyValues3( string json )
	{
		if ( string.IsNullOrWhiteSpace( json ) ) return null;
		try
		{
			using var doc = JsonDocument.Parse( json );
			return KeyValues3Node.From( doc.RootElement );
		}
		catch ( JsonException ) { return null; }
	}
}

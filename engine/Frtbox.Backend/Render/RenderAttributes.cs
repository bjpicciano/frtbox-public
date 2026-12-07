using System;
using System.Collections.Generic;
using Frtbox.Backend.Bindings;
using NativeEngine;
using Sandbox;

namespace Frtbox.Backend.Render;

// A name can hold one value of each kind at once, as native's typed tables did
internal enum AttributeKind : byte
{
	Float,
	Vector2,
	Vector3,
	Vector4,
	Matrix,
	String,
	Int,
	Combo,
	Bool,
	Texture,
	Sampler,
	Buffer,
	Pointer,
	IntVector4,
}

internal struct AttributeValue
{
	public Vector4 Vector;

	public Matrix Matrix;

	public long Integer;

	public int X, Y, Z, W;

	public object Object;

	internal static bool Same( AttributeKind kind, in AttributeValue a, in AttributeValue b ) => kind switch
	{
		AttributeKind.Float => a.Vector.x == b.Vector.x,
		AttributeKind.Vector2 => a.Vector.x == b.Vector.x && a.Vector.y == b.Vector.y,
		AttributeKind.Vector3 => a.Vector.x == b.Vector.x && a.Vector.y == b.Vector.y && a.Vector.z == b.Vector.z,
		AttributeKind.Vector4 => a.Vector == b.Vector,
		AttributeKind.Matrix => a.Matrix.Equals( b.Matrix ),
		AttributeKind.String => string.Equals( a.Object as string, b.Object as string, StringComparison.Ordinal ),
		AttributeKind.Texture => ReferenceEquals( a.Object, b.Object ) && a.Integer == b.Integer,
		AttributeKind.Sampler => Equals( a.Object, b.Object ),
		AttributeKind.IntVector4 => a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.W == b.W,
		_ => a.Integer == b.Integer,
	};
}

// Pure data, so every host has it (a dedicated server loads scenes that carry them). Not thread-safe, as native's wasn't: one owner writes it.
internal sealed class RenderAttributes : NativeObject, ICRenderAttributes
{
	readonly Dictionary<ulong, AttributeValue> values = new();

	public RenderAttributes Parent { get; private set; }

	public int Version { get; private set; }

	public int Count => values.Count;

	static ulong Key( StringToken token, AttributeKind kind ) => ((ulong)kind << 32) | token.Value;

	public static uint TokenOf( ulong key ) => (uint)key;

	public static AttributeKind KindOf( ulong key ) => (AttributeKind)(key >> 32);

	public void Set( StringToken token, AttributeKind kind, in AttributeValue value ) => Put( Key( token, kind ), value );

	void Put( ulong key, in AttributeValue value )
	{
		// A texture value keeps its texture alive, as native's strong reference did
		if ( KindOf( key ) == AttributeKind.Texture ) (value.Object as NativeResource)?.AddStrongHandle();
		if ( values.TryGetValue( key, out var old ) ) Release( key, old );
		values[key] = value;
		Version++;
	}

	static void Release( ulong key, in AttributeValue value )
	{
		if ( KindOf( key ) == AttributeKind.Texture ) (value.Object as NativeResource)?.RemoveStrongHandle();
	}

	void ReleaseAll()
	{
		foreach ( var (key, value) in values ) Release( key, value );
	}

	public bool Delete( StringToken token, AttributeKind kind )
	{
		var key = Key( token, kind );
		if ( !values.Remove( key, out var old ) ) return false;
		Release( key, old );
		Version++;
		return true;
	}

	public void DropValues()
	{
		ReleaseAll();
		values.Clear();
		Version++;
	}

	protected override void OnFree()
	{
		DropValues();
		base.OnFree();
	}

	public bool TryGet( StringToken token, AttributeKind kind, out AttributeValue value, bool includeParents = true )
	{
		var key = Key( token, kind );
		for ( var a = this; a is not null; a = includeParents ? a.Parent : null )
		{
			if ( a.values.TryGetValue( key, out value ) ) return true;
		}

		value = default;
		return false;
	}

	public Dictionary<ulong, AttributeValue>.Enumerator GetEnumerator() => values.GetEnumerator();

	void Set( StringToken t, AttributeKind kind, Vector4 v ) => Set( t, kind, new AttributeValue { Vector = v } );

	Vector4 GetVector( StringToken t, AttributeKind kind, Vector4 fallback ) => TryGet( t, kind, out var v ) ? v.Vector : fallback;

	long GetInteger( StringToken t, AttributeKind kind, long fallback ) => TryGet( t, kind, out var v ) ? v.Integer : fallback;

	void ICRenderAttributes.DeleteThis() { }

	// Textures are managed objects on this boundary; clearing one by name is all native still sees
	void ICRenderAttributes.ClearTextureValue( StringToken t ) => Delete( t, AttributeKind.Texture );

	void ICRenderAttributes.SetFloatValue( StringToken t, float value ) => Set( t, AttributeKind.Float, new Vector4( value, 0, 0, 0 ) );
	float ICRenderAttributes.GetFloatValue( StringToken t, float fallback ) => GetVector( t, AttributeKind.Float, new Vector4( fallback, 0, 0, 0 ) ).x;
	void ICRenderAttributes.DeleteFloatValue( StringToken t ) => Delete( t, AttributeKind.Float );

	void ICRenderAttributes.SetVector2DValue( StringToken t, Vector2 value ) => Set( t, AttributeKind.Vector2, new Vector4( value.x, value.y, 0, 0 ) );
	void ICRenderAttributes.DeleteVector2DValue( StringToken t ) => Delete( t, AttributeKind.Vector2 );

	void ICRenderAttributes.SetVectorValue( StringToken t, Vector3 value ) => Set( t, AttributeKind.Vector3, new Vector4( value.x, value.y, value.z, 0 ) );
	Vector3 ICRenderAttributes.GetVectorValue( StringToken t, Vector3 fallback )
	{
		var v = GetVector( t, AttributeKind.Vector3, new Vector4( fallback.x, fallback.y, fallback.z, 0 ) );
		return new Vector3( v.x, v.y, v.z );
	}

	void ICRenderAttributes.SetVector4DValue( StringToken t, Vector4 value ) => Set( t, AttributeKind.Vector4, value );
	Vector4 ICRenderAttributes.GetVector4DValue( StringToken t, Vector4 fallback ) => GetVector( t, AttributeKind.Vector4, fallback );
	void ICRenderAttributes.DeleteVector4DValue( StringToken t ) => Delete( t, AttributeKind.Vector4 );

	void ICRenderAttributes.SetVMatrixValue( StringToken t, Matrix value ) => Set( t, AttributeKind.Matrix, new AttributeValue { Matrix = value } );
	Matrix ICRenderAttributes.GetVMatrixValue( StringToken t, Matrix fallback ) => TryGet( t, AttributeKind.Matrix, out var v ) ? v.Matrix : fallback;

	void ICRenderAttributes.SetStringValue( StringToken t, string value ) => Set( t, AttributeKind.String, new AttributeValue { Object = value ?? "" } );

	void ICRenderAttributes.SetIntValue( StringToken t, int value ) => Set( t, AttributeKind.Int, new AttributeValue { Integer = value, Vector = new Vector4( value, 0, 0, 0 ) } );
	int ICRenderAttributes.GetIntValue( StringToken t, int fallback ) => (int)GetInteger( t, AttributeKind.Int, fallback );
	void ICRenderAttributes.DeleteIntValue( StringToken t ) => Delete( t, AttributeKind.Int );

	void ICRenderAttributes.SetComboValue( StringToken t, byte value ) => Set( t, AttributeKind.Combo, new AttributeValue { Integer = value } );
	byte ICRenderAttributes.GetComboValue( StringToken t, byte fallback ) => (byte)GetInteger( t, AttributeKind.Combo, fallback );

	void ICRenderAttributes.SetBoolValue( StringToken t, bool value ) => Set( t, AttributeKind.Bool, new AttributeValue { Integer = value ? 1 : 0, Vector = new Vector4( value ? 1 : 0, 0, 0, 0 ) } );
	bool ICRenderAttributes.GetBoolValue( StringToken t, bool fallback ) => GetInteger( t, AttributeKind.Bool, fallback ? 1 : 0 ) != 0;

	void ICRenderAttributes.SetSamplerValue( StringToken t, CSamplerStateDesc desc ) => Set( t, AttributeKind.Sampler, new AttributeValue { Object = desc } );

	void ICRenderAttributes.SetPtrValue( StringToken t, IntPtr ptr ) => Set( t, AttributeKind.Pointer, new AttributeValue { Integer = (long)ptr } );

	void ICRenderAttributes.SetIntVector4DValue( StringToken t, int x, int y, int z, int w ) => Set( t, AttributeKind.IntVector4, new AttributeValue { X = x, Y = y, Z = z, W = w, Vector = new Vector4( x, y, z, w ) } );

	void ICRenderAttributes.MergeToPtr( ICRenderAttributes other )
	{
		if ( other is not RenderAttributes target || ReferenceEquals( target, this ) ) return;
		foreach ( var (key, value) in values ) target.Put( key, value );
	}

	bool ICRenderAttributes.IsEmpty() => values.Count == 0;

	void ICRenderAttributes.SetParent( ICRenderAttributes parent )
	{
		var p = parent as RenderAttributes;
		// A cycle would make every lookup spin; native trusted callers, a backend can't.
		for ( var a = p; a is not null; a = a.Parent )
			if ( ReferenceEquals( a, this ) ) return;
		Parent = p;
		Version++;
	}

	void ICRenderAttributes.Clear( bool freeMemory, bool resetParent )
	{
		ReleaseAll();
		values.Clear();
		if ( freeMemory ) values.TrimExcess();
		if ( resetParent ) Parent = null;
		Version++;
	}

	public static bool AreEqual( RenderAttributes left, RenderAttributes right, bool includeParents )
	{
		if ( ReferenceEquals( left, right ) ) return true;
		var a = Flatten( left, includeParents );
		var b = Flatten( right, includeParents );
		if ( a.Count != b.Count ) return false;
		foreach ( var (key, value) in a )
		{
			if ( !b.TryGetValue( key, out var other ) || !AttributeValue.Same( KindOf( key ), value, other ) ) return false;
		}
		return true;
	}

	[ThreadStatic] static Dictionary<ulong, AttributeValue> flatLeft, flatRight;
	[ThreadStatic] static bool flatToggle;

	static Dictionary<ulong, AttributeValue> Flatten( RenderAttributes attributes, bool includeParents )
	{
		if ( attributes is null ) return Empty;
		if ( !includeParents || attributes.Parent is null ) return attributes.values;

		// Two scratch tables, used alternately, so AreEqual allocates nothing once warm
		flatToggle = !flatToggle;
		var flat = flatToggle ? (flatLeft ??= new()) : (flatRight ??= new());
		flat.Clear();
		for ( var a = attributes; a is not null; a = a.Parent )
		{
			foreach ( var (key, value) in a.values ) flat.TryAdd( key, value );
		}
		return flat;
	}

	static readonly Dictionary<ulong, AttributeValue> Empty = new();
}

internal sealed class RenderAttributesFactory : ICRenderAttributesStatic
{
	ICRenderAttributes ICRenderAttributesStatic.Create() => new RenderAttributes();

	bool ICRenderAttributesStatic.AreEqual( ICRenderAttributes left, ICRenderAttributes right, bool includeParents )
		=> RenderAttributes.AreEqual( left as RenderAttributes, right as RenderAttributes, includeParents );
}

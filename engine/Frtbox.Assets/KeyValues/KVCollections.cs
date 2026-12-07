using System.Collections;
using System.Globalization;

namespace Frtbox.Assets.KeyValues;

public sealed class KVArray : KVValue, IReadOnlyList<KVValue>
{
	public List<KVValue> Items { get; }

	public KVArray() => Items = [];
	public KVArray( IEnumerable<KVValue> items ) => Items = [.. items];

	public override KVType Type => KVType.Array;
	public int Count => Items.Count;
	public KVValue this[int index] => Items[index];

	public void Add( KVValue value ) => Items.Add( value );

	public IEnumerable<string> Strings()
	{
		foreach ( var item in Items )
			if ( item is KVString s ) yield return s.Value;
	}

	public bool TryGetNumbers( Span<double> values )
	{
		if ( Items.Count != values.Length ) return false;
		for ( int i = 0; i < values.Length; i++ )
			if ( !Items[i].TryGetDouble( out values[i] ) ) return false;
		return true;
	}

	public override bool ContentEquals( KVValue? other )
	{
		if ( other is not KVArray a || a.Items.Count != Items.Count || !FlagsEqual( other ) ) return false;
		for ( int i = 0; i < Items.Count; i++ )
			if ( !Items[i].ContentEquals( a.Items[i] ) ) return false;
		return true;
	}

	public override KVValue Clone() => new KVArray( Items.Select( x => x.Clone() ) ) { Flags = Flags };

	public IEnumerator<KVValue> GetEnumerator() => Items.GetEnumerator();
	IEnumerator IEnumerable.GetEnumerator() => Items.GetEnumerator();
}

public sealed class KVProperty( string key, KVValue value )
{
	public string Key { get; set; } = key;
	public KVValue Value { get; set; } = value;

	public string? Condition { get; set; }

	public override string ToString() => $"{Key} = {Value}";
}

// KeyValues1 repeats keys and ignores their case, so order is kept and lookups return the first match.
public sealed class KVObject : KVValue, IEnumerable<KVProperty>
{
	public List<KVProperty> Properties { get; }
	public StringComparison KeyComparison { get; }

	public KVObject( StringComparison keyComparison = StringComparison.Ordinal )
	{
		Properties = [];
		KeyComparison = keyComparison;
	}

	public override KVType Type => KVType.Object;
	public int Count => Properties.Count;

	public KVValue? this[string key]
	{
		get => Get( key );
		set
		{
			var index = IndexOf( key );
			if ( value is null )
			{
				if ( index >= 0 ) Properties.RemoveAt( index );
				return;
			}

			if ( index >= 0 ) Properties[index].Value = value;
			else Properties.Add( new KVProperty( key, value ) );
		}
	}

	public void Add( string key, KVValue value ) => Properties.Add( new KVProperty( key, value ) );

	public int IndexOf( string key )
	{
		for ( int i = 0; i < Properties.Count; i++ )
			if ( string.Equals( Properties[i].Key, key, KeyComparison ) ) return i;
		return -1;
	}

	public bool ContainsKey( string key ) => IndexOf( key ) >= 0;

	public KVValue? Get( string key )
	{
		var index = IndexOf( key );
		return index >= 0 ? Properties[index].Value : null;
	}

	public bool Remove( string key )
	{
		var index = IndexOf( key );
		if ( index < 0 ) return false;
		Properties.RemoveAt( index );
		return true;
	}

	public IEnumerable<KVValue> GetAll( string key )
	{
		foreach ( var p in Properties )
			if ( string.Equals( p.Key, key, KeyComparison ) ) yield return p.Value;
	}

	public string? GetString( string key ) => Get( key )?.AsString();

	public string GetString( string key, string fallback ) => Get( key )?.AsString() ?? fallback;

	public double GetDouble( string key, double fallback = 0 ) => Get( key ) is { } v && v.TryGetDouble( out var d ) ? d : fallback;

	public double? GetDoubleOrNull( string key ) => Get( key ) is { } v && v.TryGetDouble( out var d ) ? d : null;

	public long GetLong( string key, long fallback = 0 ) => Get( key ) is { } v && v.TryGetLong( out var l ) ? l : fallback;

	public bool GetBool( string key, bool fallback = false ) => Get( key ) is { } v && v.TryGetBool( out var b ) ? b : fallback;

	public KVObject? GetObject( string key ) => Get( key ) as KVObject;

	public KVArray? GetArray( string key ) => Get( key ) as KVArray;

	public bool TryGetVector( string key, Span<double> values ) => Get( key ) is { } v && KVVector.TryRead( v, values );

	public override bool ContentEquals( KVValue? other )
	{
		if ( other is not KVObject o || o.Properties.Count != Properties.Count || !FlagsEqual( other ) ) return false;
		for ( int i = 0; i < Properties.Count; i++ )
		{
			var a = Properties[i];
			var b = o.Properties[i];
			if ( !string.Equals( a.Key, b.Key, StringComparison.Ordinal ) || a.Condition != b.Condition || !a.Value.ContentEquals( b.Value ) ) return false;
		}
		return true;
	}

	public override KVValue Clone()
	{
		var copy = new KVObject( KeyComparison ) { Flags = Flags };
		foreach ( var p in Properties )
			copy.Properties.Add( new KVProperty( p.Key, p.Value.Clone() ) { Condition = p.Condition } );
		return copy;
	}

	public IEnumerator<KVProperty> GetEnumerator() => Properties.GetEnumerator();
	IEnumerator IEnumerable.GetEnumerator() => Properties.GetEnumerator();
}

public static class KVVector
{
	public static bool TryRead( KVValue value, Span<double> values )
	{
		if ( value is KVArray array )
		{
			if ( array.Count < values.Length ) return false;
			for ( int i = 0; i < values.Length; i++ )
				if ( !array[i].TryGetDouble( out values[i] ) ) return false;
			return true;
		}

		return value.AsString() is { } text && TryParse( text, values, out var count ) && count >= values.Length;
	}

	public static bool TryParse( ReadOnlySpan<char> text, Span<double> values, out int count )
	{
		count = 0;
		int i = 0;
		while ( i < text.Length )
		{
			while ( i < text.Length && IsSeparator( text[i] ) ) i++;
			if ( i >= text.Length ) break;
			int start = i;
			while ( i < text.Length && !IsSeparator( text[i] ) ) i++;
			if ( !double.TryParse( text[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d ) ) return false;
			if ( count < values.Length ) values[count] = d;
			count++;
		}

		return count > 0;
	}

	public static int Count( ReadOnlySpan<char> text )
	{
		Span<double> scratch = stackalloc double[16];
		return TryParse( text, scratch, out var count ) && count <= 16 ? count : -1;
	}

	static bool IsSeparator( char c ) => c is ' ' or '\t' or '[' or ']' or ',' or '\r' or '\n' or '(' or ')' or '{' or '}';
}

using System.Globalization;

namespace Frtbox.Assets.KeyValues;

public enum KVType
{
	Null,
	Boolean,
	Int,
	Double,
	String,
	Binary,
	Array,
	Object,
}

public abstract class KVValue
{
	public abstract KVType Type { get; }

	public string? Flags { get; set; }

	public bool IsNull => Type == KVType.Null;

	public virtual string? AsString() => null;

	// KeyValues1 stores every value as text.
	public virtual bool TryGetDouble( out double value )
	{
		value = 0;
		return false;
	}

	public virtual bool TryGetLong( out long value )
	{
		if ( TryGetDouble( out var d ) && d >= long.MinValue && d <= long.MaxValue )
		{
			value = (long)d;
			return true;
		}

		value = 0;
		return false;
	}

	public virtual bool TryGetBool( out bool value )
	{
		value = false;
		return false;
	}

	public KVObject? AsObject() => this as KVObject;
	public KVArray? AsArray() => this as KVArray;

	public abstract bool ContentEquals( KVValue? other );

	public abstract KVValue Clone();

	public override string ToString() => AsString() ?? Type.ToString();

	public static KVValue From( string? value ) => value is null ? new KVNull() : new KVString( value );
	public static KVValue From( bool value ) => new KVBool( value );
	public static KVValue From( long value ) => new KVInt( value );
	public static KVValue From( double value ) => new KVDouble( value );

	protected bool FlagsEqual( KVValue other ) => string.Equals( Flags, other.Flags, StringComparison.Ordinal );
}

public sealed class KVNull : KVValue
{
	public override KVType Type => KVType.Null;
	public override bool ContentEquals( KVValue? other ) => other is KVNull && FlagsEqual( other );
	public override KVValue Clone() => new KVNull { Flags = Flags };
}

public sealed class KVBool( bool value ) : KVValue
{
	public bool Value { get; set; } = value;
	public override KVType Type => KVType.Boolean;
	public override string AsString() => Value ? "true" : "false";

	public override bool TryGetBool( out bool value )
	{
		value = Value;
		return true;
	}

	public override bool TryGetDouble( out double value )
	{
		value = Value ? 1 : 0;
		return true;
	}

	public override bool ContentEquals( KVValue? other ) => other is KVBool b && b.Value == Value && FlagsEqual( other );
	public override KVValue Clone() => new KVBool( Value ) { Flags = Flags };
}

public sealed class KVInt : KVValue
{
	long value;

	public KVInt( long value ) => this.value = value;

	// Keeps the file's spelling (+5, 007, 0x1F) so it writes back unchanged.
	internal KVInt( long value, string? text )
	{
		this.value = value;
		Text = text;
	}

	public long Value
	{
		get => value;
		set
		{
			this.value = value;
			Text = null;
		}
	}

	public string? Text { get; private set; }

	public override KVType Type => KVType.Int;
	public override string AsString() => Text ?? Value.ToString( CultureInfo.InvariantCulture );

	public override bool TryGetDouble( out double value )
	{
		value = Value;
		return true;
	}

	public override bool TryGetLong( out long value )
	{
		value = Value;
		return true;
	}

	public override bool TryGetBool( out bool value )
	{
		value = Value != 0;
		return true;
	}

	public override bool ContentEquals( KVValue? other ) => other is KVInt i && i.Value == Value && FlagsEqual( other );
	public override KVValue Clone() => new KVInt( value, Text ) { Flags = Flags };
}

public sealed class KVDouble : KVValue
{
	double value;

	public KVDouble( double value ) => this.value = value;

	internal KVDouble( double value, string? text )
	{
		this.value = value;
		Text = text;
	}

	public double Value
	{
		get => value;
		set
		{
			this.value = value;
			Text = null;
		}
	}

	public string? Text { get; private set; }

	public override KVType Type => KVType.Double;
	public override string AsString() => Text ?? Format( value );

	public override bool TryGetDouble( out double value )
	{
		value = this.value;
		return true;
	}

	public override bool TryGetBool( out bool value )
	{
		value = this.value != 0;
		return true;
	}

	// Always with a decimal point so it reads back as a double.
	public static string Format( double value )
	{
		if ( double.IsNaN( value ) ) return "nan";
		if ( double.IsPositiveInfinity( value ) ) return "inf";
		if ( double.IsNegativeInfinity( value ) ) return "-inf";

		var text = value.ToString( "R", CultureInfo.InvariantCulture );
		return text.AsSpan().IndexOfAny( ".eE" ) < 0 ? text + ".0" : text;
	}

	// By bits, so -0.0 and 0.0 differ (they write differently), but every NaN is the same value.
	public override bool ContentEquals( KVValue? other ) => other is KVDouble d && SameBits( d.value, value ) && FlagsEqual( other );

	static bool SameBits( double a, double b ) => BitConverter.DoubleToInt64Bits( a ) == BitConverter.DoubleToInt64Bits( b ) || double.IsNaN( a ) && double.IsNaN( b );
	public override KVValue Clone() => new KVDouble( value, Text ) { Flags = Flags };
}

public sealed class KVString( string value ) : KVValue
{
	public string Value { get; set; } = value;

	public bool IsMultiline { get; set; }

	public override KVType Type => KVType.String;
	public override string AsString() => Value;

	public override bool TryGetDouble( out double value )
	{
		return double.TryParse( Value.AsSpan().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value );
	}

	public override bool TryGetBool( out bool value )
	{
		var text = Value.AsSpan().Trim();
		if ( text.Equals( "true", StringComparison.OrdinalIgnoreCase ) ) { value = true; return true; }
		if ( text.Equals( "false", StringComparison.OrdinalIgnoreCase ) ) { value = false; return true; }
		if ( double.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d ) ) { value = d != 0; return true; }
		value = false;
		return false;
	}

	public override bool ContentEquals( KVValue? other ) => other is KVString s && s.Value == Value && s.IsMultiline == IsMultiline && FlagsEqual( other );
	public override KVValue Clone() => new KVString( Value ) { Flags = Flags, IsMultiline = IsMultiline };
}

public sealed class KVBinary( byte[] value ) : KVValue
{
	public byte[] Value { get; set; } = value;
	public override KVType Type => KVType.Binary;
	public override bool ContentEquals( KVValue? other ) => other is KVBinary b && b.Value.AsSpan().SequenceEqual( Value ) && FlagsEqual( other );
	public override KVValue Clone() => new KVBinary( (byte[])Value.Clone() ) { Flags = Flags };
}

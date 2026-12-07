using System.Reflection;

namespace Facepunch.ActionGraphs;

public enum MessageLevel
{
	Info,
	Warning,
	Error
}

[Flags]
public enum PropertyFlags
{
	None = 0,
	Required = 1
}

[Flags]
public enum InputFlags
{
	None = 0,
	Required = 1
}

[Flags]
public enum OutputFlags
{
	None = 0
}

// Clean room: each name is taken from the MIT source or is our choice. static readonly, not const, so our choices can change without recompiling callers.
public static class ParameterNames
{
	// Signal and Target: our choice, after the underscore-prefixed names below.
	public static readonly string Signal = "_signal";

	public static readonly string Target = "_target";

	// SceneNodes.cs
	public static readonly string Result = "_result";

	// SceneRefNodeDefinition.Legacy.cs
	public static readonly string Type = "T";

	// ConstantNodes.cs
	public static readonly string Name = "name";

	// ConstantNodes.cs, SceneRefNodeDefinition.Legacy.cs
	public static readonly string Value = "value";

	// IsStatic and Kind: our choice, nothing in the MIT source or data shows these names.
	public static readonly string IsStatic = "isStatic";

	public static readonly string Kind = "kind";
}

public sealed record DisplayInfo(
	string Title,
	string? Description = null,
	string? Group = null,
	string? Icon = null,
	IReadOnlyList<string>? Aliases = null,
	IReadOnlyList<string>? Tags = null,
	bool Hidden = false )
{
	public static DisplayInfo FromAttributes( MemberInfo member )
	{
		var attributes = member.GetCustomAttributes( true );

		return new DisplayInfo(
			attributes.OfType<ITitleAttribute>().FirstOrDefault()?.Value ?? member.Name,
			attributes.OfType<IDescriptionAttribute>().FirstOrDefault()?.Value,
			attributes.OfType<IGroupAttribute>().FirstOrDefault()?.Value,
			attributes.OfType<IIconAttribute>().FirstOrDefault()?.Value );
	}
}

public sealed record PropertyDefinition( string Name, Type Type, PropertyFlags Flags, DisplayInfo Display )
{
	public IReadOnlyCollection<Attribute> Attributes { get; init; } = Array.Empty<Attribute>();
	public object? DefaultValue { get; init; }

	public Type? GenericParameter { get; init; }

	public bool IsRequired => (Flags & PropertyFlags.Required) != 0;
}

public sealed record InputDefinition( string Name, Type Type, InputFlags Flags, DisplayInfo Display )
{
	public IReadOnlyCollection<Attribute> Attributes { get; init; } = Array.Empty<Attribute>();
	public object? Default { get; init; }
	public bool IsTarget { get; init; }
	public bool IsSignal { get; init; }
	public bool IsRequired => (Flags & InputFlags.Required) != 0;

	public static InputDefinition Target( Type type, object? defaultValue = null ) =>
		new( ParameterNames.Target, type, InputFlags.None, new DisplayInfo( "Target" ) ) { IsTarget = true, Default = defaultValue };

	public static InputDefinition PrimarySignal() =>
		new( ParameterNames.Signal, typeof( Signal ), InputFlags.None, new DisplayInfo( "Signal" ) ) { IsSignal = true };
}

public sealed record OutputDefinition( string Name, Type Type, OutputFlags Flags, DisplayInfo Display )
{
	public IReadOnlyCollection<Attribute> Attributes { get; init; } = Array.Empty<Attribute>();
	public bool IsSignal { get; init; }

	public static OutputDefinition PrimarySignal() =>
		new( ParameterNames.Signal, typeof( Signal ), OutputFlags.None, new DisplayInfo( "Signal" ) ) { IsSignal = true };
}

public sealed class Variable
{
	public string Name { get; }
	public Type Type { get; set; }
	public object? DefaultValue { get; set; }

	public Variable( string name, Type type, object? defaultValue = null )
	{
		Name = name;
		Type = type;
		DefaultValue = defaultValue;
	}
}

public enum AssignmentKind
{
	Set,
	Add,
	Subtract
}

public readonly struct Null;

public interface IMessageContext
{
	string StackTraceIdentifier { get; }
}

public sealed record ValidationMessage( IMessageContext Context, MessageLevel Level, string Value )
{
	public bool IsError => Level == MessageLevel.Error;
	public bool IsWarning => Level == MessageLevel.Warning;
}

public sealed class Signal
{
	private Signal()
	{
	}
}

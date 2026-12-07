namespace Facepunch.ActionGraphs;

// Nothing reads these while ActionGraph is unsupported; they exist so that engine attribute declarations compile.

public interface IPureAttribute;

public interface IImpureAttribute;

public interface ITargetAttribute;

public interface IPropertyAttribute;

public interface IExposeWhenCachedAttribute;

public interface ITitleAttribute
{
	string Value { get; }
}

public interface IDescriptionAttribute
{
	string Value { get; }
}

public interface IGroupAttribute
{
	string Value { get; }
}

public interface IIconAttribute
{
	string Value { get; }
}

public interface INodeAttribute
{
	string Identifier { get; }
	bool DefaultInputSignal { get; }
	bool DefaultOutputSignal { get; }
	bool InheritAsync { get; }
}

[AttributeUsage( AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Constructor )]
public class NodeAttribute : Attribute, INodeAttribute
{
	public string Identifier { get; }
	public bool DefaultInputSignal { get; set; } = true;
	public bool DefaultOutputSignal { get; set; } = true;
	public bool InheritAsync { get; set; }

	public NodeAttribute( string identifier )
	{
		Identifier = identifier;
	}
}

[AttributeUsage( AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Constructor | AttributeTargets.Class | AttributeTargets.Struct )]
public sealed class TagsAttribute : Attribute
{
	public IReadOnlyList<string> Value { get; }

	public TagsAttribute( params string[] tags )
	{
		Value = tags;
	}
}

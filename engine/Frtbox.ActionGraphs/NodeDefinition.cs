using System.Linq.Expressions;
using System.Reflection;
using Facepunch.ActionGraphs.Compilation;

namespace Facepunch.ActionGraphs;

[AttributeUsage( AttributeTargets.Class )]
public sealed class NodeDefinitionAttribute : Attribute;

[AttributeUsage( AttributeTargets.Parameter )]
public sealed class TargetAttribute : Attribute, ITargetAttribute;

[AttributeUsage( AttributeTargets.Parameter )]
public sealed class PropertyAttribute : Attribute, IPropertyAttribute;

// No graph is bound or compiled while ActionGraph is unsupported, so OnBind and OnBuildExpression are never called.
public abstract class NodeDefinition
{
	public NodeLibrary NodeLibrary { get; }
	public string Identifier { get; }

	public virtual DisplayInfo DisplayInfo => new( Identifier );
	public virtual IReadOnlyCollection<Attribute> Attributes => Array.Empty<Attribute>();

	protected NodeDefinition( NodeLibrary nodeLibrary, string identifier )
	{
		NodeLibrary = nodeLibrary;
		Identifier = identifier;
	}

	public NodeBinding Bind( BindingSurface surface ) => OnBind( surface );

	public Expression BuildExpression( INodeExpressionBuilder builder ) => OnBuildExpression( builder );

	public void InvalidateDefaultBindings() => OnDefaultBindingsInvalidated();

	protected abstract NodeBinding OnBind( BindingSurface surface );

	protected abstract Expression OnBuildExpression( INodeExpressionBuilder builder );

	protected virtual void OnDefaultBindingsInvalidated()
	{
	}

	public override string ToString() => Identifier;
}

public sealed class MethodBinder
{
	public MethodBase Method { get; }

	internal MethodBinder( MethodBase method )
	{
		Method = method;
	}

	public Expression BuildExpression( INodeExpressionBuilder builder ) =>
		throw ActionGraphSupportException.Create();
}

public sealed class PropertyNodeDefinition : NodeDefinition
{
	public const string Ident = "property";

	internal PropertyNodeDefinition( NodeLibrary nodeLibrary )
		: base( nodeLibrary, Ident )
	{
	}

	public override DisplayInfo DisplayInfo { get; } = new( "Property", Hidden: true );

	protected override NodeBinding OnBind( BindingSurface surface ) => NodeBinding.Create( DisplayInfo );

	protected override Expression OnBuildExpression( INodeExpressionBuilder builder ) =>
		throw ActionGraphSupportException.Create();
}

public sealed class MethodCallNodeDefinition : NodeDefinition
{
	public const string Ident = "call";

	internal MethodCallNodeDefinition( NodeLibrary nodeLibrary )
		: base( nodeLibrary, Ident )
	{
	}

	public override DisplayInfo DisplayInfo { get; } = new( "Call Method", Hidden: true );

	public MethodBinder GetBinder( MethodBase method ) => new( method );

	protected override NodeBinding OnBind( BindingSurface surface ) => NodeBinding.Create( DisplayInfo );

	protected override Expression OnBuildExpression( INodeExpressionBuilder builder ) =>
		throw ActionGraphSupportException.Create();
}

internal sealed class PlaceholderNodeDefinition( NodeLibrary nodeLibrary, string identifier ) : NodeDefinition( nodeLibrary, identifier )
{
	protected override NodeBinding OnBind( BindingSurface surface ) => NodeBinding.Create( DisplayInfo );

	protected override Expression OnBuildExpression( INodeExpressionBuilder builder ) =>
		throw ActionGraphSupportException.Create();
}

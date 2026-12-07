using System.Linq.Expressions;

namespace Facepunch.ActionGraphs.Compilation;

// Graphs are never compiled while ActionGraph is unsupported; these let custom node definitions compile.

public interface IOutputValue
{
	Type Type { get; }

	Expression Assign( Expression value );
}

public interface INodeExpressionBuilder
{
	Node Node { get; }
	NodeBinding Binding { get; }

	ParameterExpression CreateLocal( Type type, string? name = null );
	Expression GetVariableValue( Variable variable );
	Expression GetPropertyValue( Node.Property property );
	Expression GetInputValue( Node.Input input );
	LambdaExpression GetInputValueFunc( Node.Input input );
	IOutputValue GetOutputValue( Node.Output valueOutput );
	IOutputValue GetOutputValue( Node.Output signalOutput, Node.Output valueOutput );
	Expression RunOutputSignal( Node.Output signalOutput );
}

public static class NodeExpressionBuilderExtensions
{
	public static Expression GetInputValue( this INodeExpressionBuilder builder, InputDefinition input ) =>
		builder.GetInputValue( builder.Node.Inputs[input.Name] );

	public static Expression GetPropertyValue( this INodeExpressionBuilder builder, PropertyDefinition property ) =>
		builder.GetPropertyValue( builder.Node.Properties[property.Name] );

	public static IOutputValue GetOutputValue( this INodeExpressionBuilder builder, OutputDefinition output ) =>
		builder.GetOutputValue( builder.Node.Outputs[output.Name] );

	public static IOutputValue GetOutputValue( this INodeExpressionBuilder builder ) =>
		builder.GetOutputValue( builder.Node.Outputs.Values.Single( x => !x.IsSignal ) );

	public static T GetBindingTarget<T>( this INodeExpressionBuilder builder ) =>
		(T)builder.Binding.Target!;
}

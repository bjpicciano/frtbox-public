using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Facepunch.ActionGraphs;

public interface IActionGraphDelegate
{
	ActionGraph Graph { get; }

	IReadOnlyDictionary<string, object?> Defaults { get; }

	Type DelegateType { get; }

	Delegate Delegate { get; }
}

public interface IActionGraphDelegate<out T> : IActionGraphDelegate
	where T : Delegate
{
	new T Delegate { get; }
}

public sealed class ActionGraphDelegate<T> : IActionGraphDelegate<T>
	where T : Delegate
{
	private static readonly IReadOnlyDictionary<string, object?> NoDefaults = new Dictionary<string, object?>();

	public ActionGraph Graph { get; }
	public IReadOnlyDictionary<string, object?> Defaults { get; }
	public Type DelegateType => typeof( T );
	public T Delegate { get; }

	Delegate IActionGraphDelegate.Delegate => Delegate;

	internal ActionGraphDelegate( ActionGraph graph, IReadOnlyDictionary<string, object?>? defaults )
	{
		Graph = graph;
		Defaults = defaults ?? NoDefaults;
		Delegate = (T)InertDelegate.CreateInvoker( typeof( T ), this );
	}

	public static implicit operator T( ActionGraphDelegate<T> graphDelegate ) => graphDelegate.Delegate;
}

public static class ActionGraphDelegateExtensions
{
	public static IActionGraphDelegate? GetActionGraphInstance( this Delegate? deleg ) =>
		deleg is not null && InertDelegate.Instances.TryGetValue( deleg, out var instance ) ? instance : null;

	public static IEnumerable<IActionGraphDelegate> GetActionGraphInstances( this Delegate? deleg ) =>
		deleg?.GetInvocationList().Select( GetActionGraphInstance ).OfType<IActionGraphDelegate>()
		?? Enumerable.Empty<IActionGraphDelegate>();

	public static IEnumerable<ActionGraph> GetActionGraphs( this Delegate? deleg ) =>
		deleg.GetActionGraphInstances().Select( x => x.Graph );

	public static bool IsActionGraph( this Delegate? deleg ) =>
		deleg.GetActionGraphInstances().Any();
}

internal static class InertDelegate
{
	// Combining delegates keeps the original instances in the invocation list, so lookups work for multicast delegates too.
	public static ConditionalWeakTable<Delegate, IActionGraphDelegate> Instances { get; } = new();

	private static readonly ConcurrentDictionary<Type, Func<IActionGraphDelegate, Delegate>> Factories = new();

	private static readonly MethodInfo KeepAlive = typeof( GC ).GetMethod( nameof( GC.KeepAlive ) )!;

	public static IActionGraphDelegate Create( ActionGraph graph, Type delegateType, IReadOnlyDictionary<string, object?>? defaults )
	{
		if ( !typeof( Delegate ).IsAssignableFrom( delegateType ) || delegateType.IsAbstract )
		{
			throw new ArgumentException( $"Expected a concrete delegate type, got '{delegateType}'.", nameof( delegateType ) );
		}

		var wrapperType = typeof( ActionGraphDelegate<> ).MakeGenericType( delegateType );

		return (IActionGraphDelegate)Activator.CreateInstance( wrapperType,
			BindingFlags.Instance | BindingFlags.NonPublic, null, new object?[] { graph, defaults }, null )!;
	}

	public static Delegate CreateInvoker( Type delegateType, IActionGraphDelegate owner )
	{
		var invoker = Factories.GetOrAdd( delegateType, BuildFactory )( owner );
		Instances.AddOrUpdate( invoker, owner );
		return invoker;
	}

	// The inner lambda closes over owner so that every call makes a distinct delegate instance.
	private static Func<IActionGraphDelegate, Delegate> BuildFactory( Type delegateType )
	{
		var invoke = delegateType.GetMethod( "Invoke" )
			?? throw new ArgumentException( $"'{delegateType}' has no Invoke method.", nameof( delegateType ) );

		var owner = Expression.Parameter( typeof( IActionGraphDelegate ), "owner" );
		var parameters = invoke.GetParameters()
			.Select( x => Expression.Parameter( x.ParameterType, x.Name ) )
			.ToArray();

		var body = new List<Expression> { Expression.Call( KeepAlive, owner ) };

		foreach ( var (parameter, info) in parameters.Zip( invoke.GetParameters() ) )
		{
			if ( info.IsOut && info.ParameterType.IsByRef )
			{
				body.Add( Expression.Assign( parameter, Expression.Default( info.ParameterType.GetElementType()! ) ) );
			}
		}

		body.Add( InertResult( invoke.ReturnType ) );

		var inner = Expression.Lambda( delegateType, Expression.Block( invoke.ReturnType, body ), parameters );
		var outer = Expression.Lambda<Func<IActionGraphDelegate, Delegate>>( inner, owner );

		return outer.Compile();
	}

	private static Expression InertResult( Type returnType )
	{
		if ( returnType == typeof( void ) ) return Expression.Empty();

		if ( returnType == typeof( Task ) )
		{
			return Expression.Property( null, typeof( Task ).GetProperty( nameof( Task.CompletedTask ) )! );
		}

		if ( returnType.IsConstructedGenericType && returnType.GetGenericTypeDefinition() == typeof( Task<> ) )
		{
			var resultType = returnType.GetGenericArguments()[0];
			var fromResult = typeof( Task ).GetMethod( nameof( Task.FromResult ) )!.MakeGenericMethod( resultType );

			return Expression.Call( fromResult, Expression.Default( resultType ) );
		}

		// default(ValueTask) and default(ValueTask<T>) are already completed.
		return Expression.Default( returnType );
	}
}

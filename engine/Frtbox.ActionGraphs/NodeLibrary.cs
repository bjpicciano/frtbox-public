using System.Reflection;

namespace Facepunch.ActionGraphs;

public interface ITypeLoader
{
	string TypeToIdentifier( Type type );
	Type TypeFromIdentifier( string value );
	PropertyInfo GetProperty( Type declaringType, string name );
	FieldInfo GetField( Type declaringType, string name );
	IReadOnlyList<ConstructorInfo> GetConstructors( Type declaringType );
	IReadOnlyList<MethodInfo> GetMethods( Type declaringType, string name );
	Type GetNestedType( Type declaringType, string name );
	Type MakeArrayType( Type elementType, int? rank );
	Type MakeGenericType( Type genericTypeDefinition, Type[] genericArguments );
}

public interface IGraphLoader
{
	ActionGraph LoadGraph( string path );
}

internal sealed class NoGraphLoader : IGraphLoader
{
	public static NoGraphLoader Instance { get; } = new();

	public ActionGraph LoadGraph( string path ) => throw new InvalidOperationException( $"No graph loader to load '{path}'." );
}

public sealed record AddAssemblyResult( bool AlreadyAdded, IReadOnlyDictionary<MethodBase, Exception> Errors );

public sealed class NodeLibrary
{
	private static readonly IReadOnlyDictionary<MethodBase, Exception> NoErrors = new Dictionary<MethodBase, Exception>();

	private readonly HashSet<Assembly> _assemblies = new();
	private readonly Lock _lock = new();

	public ITypeLoader TypeLoader { get; }
	public IGraphLoader GraphLoader { get; }

	public NodeDefinition CallMethod { get; }

	public NodeDefinition Property { get; }

	public event EventHandler<Exception>? VoidTaskFaulted
	{
		add { }
		remove { }
	}

	public NodeLibrary( ITypeLoader typeLoader, IGraphLoader? graphLoader = null )
	{
		TypeLoader = typeLoader;
		GraphLoader = graphLoader ?? NoGraphLoader.Instance;
		CallMethod = new MethodCallNodeDefinition( this );
		Property = new PropertyNodeDefinition( this );
	}

	public IReadOnlyCollection<Assembly> Assemblies
	{
		get
		{
			lock ( _lock ) return _assemblies.ToArray();
		}
	}

	public AddAssemblyResult AddAssembly( Assembly assembly )
	{
		lock ( _lock )
		{
			return new AddAssemblyResult( !_assemblies.Add( assembly ), NoErrors );
		}
	}

	public void Reset()
	{
		lock ( _lock ) _assemblies.Clear();
	}

	public bool RemoveAssembly( Assembly assembly )
	{
		lock ( _lock ) return _assemblies.Remove( assembly );
	}

	public bool IsPure( MethodInfo method )
	{
		var attributes = method.GetCustomAttributes( true );

		if ( attributes.OfType<IImpureAttribute>().Any() ) return false;
		if ( attributes.OfType<IPureAttribute>().Any() ) return true;

		return method.IsSpecialName && method.Name.StartsWith( "get_", StringComparison.Ordinal );
	}

	public IEnumerable<ActionGraph> GetGraphs() => Enumerable.Empty<ActionGraph>();

	public IEnumerable<ActionGraph> GetGraphs( Guid guid ) => Enumerable.Empty<ActionGraph>();

	public NodeDefinition Get( string identifier ) => TryGetDefinition( identifier, out var definition ) ? definition! : throw new KeyNotFoundException( $"No node definition '{identifier}'." );

	public bool TryGetDefinition( string identifier, out NodeDefinition? definition )
	{
		definition = identifier == CallMethod.Identifier ? CallMethod
			: identifier == Property.Identifier ? Property
			: null;
		return definition is not null;
	}
}

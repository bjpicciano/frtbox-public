using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Facepunch.ActionGraphs;

public sealed class Node
{
	public int Id { get; }
	public ActionGraph ActionGraph { get; }
	public NodeDefinition Definition { get; }
	public NodeBinding Binding { get; }

	public PropertyCollection Properties { get; }
	public InputCollection Inputs { get; }
	public OutputCollection Outputs { get; }

	internal Node( int id, ActionGraph actionGraph, NodeDefinition definition )
	{
		Id = id;
		ActionGraph = actionGraph;
		Definition = definition;
		Binding = NodeBinding.Create( definition.DisplayInfo );
		Properties = new PropertyCollection( this );
		Inputs = new InputCollection( this );
		Outputs = new OutputCollection( this );
	}

	public void MarkDirty()
	{
	}

	public void UpdateParameters()
	{
	}

	public override string ToString() => $"{Definition.Identifier} #{Id}";

	public sealed class Property
	{
		public Node Node { get; }
		public PropertyDefinition Definition { get; }
		public string Name => Definition.Name;
		public Type Type => Definition.Type;
		public object? Value { get; set; }

		internal Property( Node node, string name )
		{
			Node = node;
			Definition = new PropertyDefinition( name, typeof( object ), PropertyFlags.None, new DisplayInfo( name ) );
		}
	}

	public sealed class Input
	{
		public Node Node { get; }
		public InputDefinition Definition { get; }
		public string Name => Definition.Name;
		public Type Type => Definition.Type;
		public bool IsTarget => Definition.IsTarget;
		public bool IsSignal => Definition.IsSignal;
		public object? Value { get; set; }
		public Output? Link { get; private set; }
		public bool IsLinked => Link is not null;

		internal Input( Node node, string name )
		{
			Node = node;
			Definition = new InputDefinition( name, typeof( object ), InputFlags.None, new DisplayInfo( name ) )
			{
				IsTarget = name == ParameterNames.Target,
				IsSignal = name == ParameterNames.Signal
			};
		}

		public void SetLink( Output output ) => Link = output;
		public void ClearLinks() => Link = null;
	}

	public sealed class Output
	{
		public Node Node { get; }
		public OutputDefinition Definition { get; }
		public string Name => Definition.Name;
		public Type Type => Definition.Type;
		public bool IsSignal => Definition.IsSignal;
		public bool IsLinked => false;

		internal Output( Node node, string name )
		{
			Node = node;
			Definition = new OutputDefinition( name, typeof( object ), OutputFlags.None, new DisplayInfo( name ) )
			{
				IsSignal = name == ParameterNames.Signal
			};
		}
	}

	public abstract class SocketCollection<T> : IReadOnlyDictionary<string, T>
		where T : class
	{
		private readonly Dictionary<string, T> _items = new();
		private readonly Func<string, T> _create;

		private protected SocketCollection( Func<string, T> create )
		{
			_create = create;
		}

		public T this[string key]
		{
			get
			{
				if ( !_items.TryGetValue( key, out var item ) ) _items[key] = item = _create( key );
				return item;
			}
		}

		public IEnumerable<string> Keys => _items.Keys;
		public IEnumerable<T> Values => _items.Values;
		public int Count => _items.Count;
		public bool ContainsKey( string key ) => _items.ContainsKey( key );
		public bool TryGetValue( string key, [MaybeNullWhen( false )] out T value ) => _items.TryGetValue( key, out value );
		public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => _items.GetEnumerator();
		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
	}

	public sealed class PropertyCollection : SocketCollection<Property>
	{
		internal PropertyCollection( Node node ) : base( name => new Property( node, name ) )
		{
		}

		public Property Type => this[ParameterNames.Type];
		public Property Name => this[ParameterNames.Name];
		public Property Kind => this[ParameterNames.Kind];
	}

	public sealed class InputCollection : SocketCollection<Input>
	{
		internal InputCollection( Node node ) : base( name => new Input( node, name ) )
		{
		}

		public Input Signal => this[ParameterNames.Signal];
		public Input Target => this[ParameterNames.Target];
		public Input Result => this[ParameterNames.Result];
	}

	public sealed class OutputCollection : SocketCollection<Output>
	{
		internal OutputCollection( Node node ) : base( name => new Output( node, name ) )
		{
		}

		public Output Signal => this[ParameterNames.Signal];
		public Output Result => this[ParameterNames.Result];
	}
}

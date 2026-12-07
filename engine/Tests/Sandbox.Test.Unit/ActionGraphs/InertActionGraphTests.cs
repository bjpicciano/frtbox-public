using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Facepunch.ActionGraphs;
using Frtbox.ActionGraphs;
using Sandbox.ActionGraphs;
using Sandbox.Engine;

namespace ActionGraphTests;

[TestClass]
[DoNotParallelize]
public class InertActionGraphTests
{
	public delegate bool TryLookup( int key, out string value );

	public sealed class Holder
	{
		public Action OnUse { get; set; }
		public Func<Task> OnUseAsync { get; set; }
		public Func<int, string> Describe { get; set; }
		public TryLookup Lookup { get; set; }
		public Action Unset { get; set; }
		public Action OnceInArray { get; set; }
		public Action WithNull { get; set; }
		public int Health { get; set; }
	}

	private sealed record Location( string Name ) : ISourceLocation
	{
		public override string ToString() => Name;
	}

	// The stand-in doesn't read graphs: this only needs to be a document it must not change, number formatting and key order included
	private const string Graph = """
		{
			"__version": 9,
			"__guid": "6c1b8f7e-1d2a-4c55-9a0e-2f7b6a1d9e31",
			"UserData": { "Title": "On Use", "ReferencedComponentTypes": [ "Sandbox.ModelRenderer" ] },
			"Variables": [ { "Name": "speed", "Type": "System.Single", "Default": 1.50 } ],
			"Nodes": [
				{ "Id": 0, "Type": "input" },
				{ "Id": 1, "Type": "scene.ref", "Properties": { "gameobject": { "_type": "gameobject", "go": "0f9cbd35-6a51-4a35-8d4e-4b1f3e2a7c10" } } },
				{ "Id": 2, "Type": "call", "Properties": { "_name": "Destroy", "_type": "Sandbox.GameObject", "_isStatic": false } }
			],
			"Links": [ { "SrcId": 0, "SrcName": "_signal", "DstId": 2, "DstName": "_signal" }, { "SrcId": 1, "SrcName": "_result", "DstId": 2, "DstName": "_target" } ]
		}
		""";

	private const string OtherGraph = """{ "__version": 9, "__guid": "a3e0c2d4-5b6f-4e71-8a9b-0c1d2e3f4a5b", "Nodes": [ { "Id": 0, "Type": "input" } ] }""";

	private static string HolderJson => $$"""
		{
			"OnUse": {{Graph}},
			"OnUseAsync": [ {{Graph}}, {{OtherGraph}} ],
			"Describe": {{OtherGraph}},
			"Lookup": {{OtherGraph}},
			"Unset": null,
			"OnceInArray": [ {{OtherGraph}} ],
			"WithNull": [ {{OtherGraph}}, null ],
			"Health": 10
		}
		""";

	private NodeLibrary _previousNodeLibrary;
	private readonly List<string> _warnings = new();

	[TestInitialize]
	public void Initialize()
	{
		_previousNodeLibrary = Game.NodeLibrary;
		Game.NodeLibrary = new NodeLibrary( new TypeLoader( () => GlobalContext.Current.TypeLibrary ) );

		ActionGraphSupport.ResetWarnings();
		ActionGraphSupport.Warning += _warnings.Add;
	}

	[TestCleanup]
	public void Cleanup()
	{
		ActionGraphSupport.Warning -= _warnings.Add;
		Game.NodeLibrary = _previousNodeLibrary;
	}

	private static T Read<T>( string json, string location )
	{
		using var scope = ActionGraph.PushSerializationOptions( new SerializationOptions( SourceLocation: new Location( location ) ) );
		return JsonSerializer.Deserialize<T>( json, Json.options );
	}

	private static JsonObject Write<T>( T value ) => JsonSerializer.SerializeToNode( value, Json.options )!.AsObject();

	private static void AssertSameJson( JsonNode expected, JsonNode actual, string what )
	{
		Assert.IsTrue( JsonNode.DeepEquals( expected, actual ),
			$"{what} changed.\nExpected: {expected?.ToJsonString()}\nActual: {actual?.ToJsonString()}" );
	}

	[TestMethod]
	public void GraphsSurviveLoadEditSave()
	{
		var original = JsonNode.Parse( HolderJson )!.AsObject();

		var holder = Read<Holder>( HolderJson, "scenes/survive.scene" );
		holder.Health = 20;

		var saved = Write( holder );

		foreach ( var key in new[] { "OnUse", "OnUseAsync", "Describe", "Lookup", "Unset", "OnceInArray", "WithNull" } )
		{
			AssertSameJson( original[key], saved[key], key );
		}

		Assert.AreEqual( 20, saved["Health"]!.GetValue<int>() );

		var resaved = Write( Read<Holder>( saved.ToJsonString(), "scenes/survive.scene" ) );
		AssertSameJson( saved, resaved, "The second save" );
	}

	[TestMethod]
	public async Task GraphDelegatesDoNothing()
	{
		var holder = Read<Holder>( HolderJson, "scenes/inert.scene" );

		Assert.IsNotNull( holder.OnUse );
		holder.OnUse();

		Assert.IsNotNull( holder.OnUseAsync );
		Assert.AreEqual( 2, holder.OnUseAsync.GetInvocationList().Length );
		var task = holder.OnUseAsync();
		Assert.IsTrue( task.IsCompletedSuccessfully );
		await task;

		Assert.IsNull( holder.Describe( 5 ) );

		Assert.IsFalse( holder.Lookup( 5, out var value ) );
		Assert.IsNull( value );

		Assert.IsNull( holder.Unset );
	}
}

// TypeConverter writes every Type in scenes and resources, so it has to work for real
[TestClass]
public class ActionGraphTypeConverterTests
{
	private sealed class Loader : ITypeLoader
	{
		public List<string> Calls { get; } = new();

		public string TypeToIdentifier( Type type ) => type.FullName!;

		public Type TypeFromIdentifier( string value )
		{
			Calls.Add( value );
			return Type.GetType( value ) ?? typeof( ActionGraphTypeConverterTests ).Assembly.GetType( value )
				?? throw new Exception( $"Unable to find type '{value}'." );
		}

		public PropertyInfo GetProperty( Type declaringType, string name ) => throw new NotSupportedException();
		public FieldInfo GetField( Type declaringType, string name ) => throw new NotSupportedException();
		public IReadOnlyList<ConstructorInfo> GetConstructors( Type declaringType ) => throw new NotSupportedException();
		public IReadOnlyList<MethodInfo> GetMethods( Type declaringType, string name ) => throw new NotSupportedException();
		public Type GetNestedType( Type declaringType, string name ) => declaringType.GetNestedType( name )!;
		public Type MakeArrayType( Type elementType, int? rank ) => rank is { } r ? elementType.MakeArrayType( r ) : elementType.MakeArrayType();
		public Type MakeGenericType( Type genericTypeDefinition, Type[] genericArguments ) => genericTypeDefinition.MakeGenericType( genericArguments );
	}

	public sealed class Nested;

	private static JsonSerializerOptions Options( Loader loader ) => new() { Converters = { new Facepunch.ActionGraphs.TypeConverter( loader ) } };

	[TestMethod]
	[DataRow( typeof( int[] ) )]
	[DataRow( typeof( int[,] ) )]
	[DataRow( typeof( List<int> ) )]
	[DataRow( typeof( Dictionary<string, List<float>[]> ) )]
	[DataRow( typeof( int? ) )]
	[DataRow( typeof( List<> ) )]
	public void CompositeTypesRoundTrip( Type type )
	{
		var options = Options( new Loader() );
		var json = JsonSerializer.Serialize( type, options );

		Assert.AreEqual( type, JsonSerializer.Deserialize<Type>( json, options ), json );
	}
}

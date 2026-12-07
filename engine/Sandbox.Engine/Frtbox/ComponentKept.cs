using Facepunch.ActionGraphs;
using Sandbox.Engine;

namespace Sandbox;

// Not a doc comment: the editor shows the type's description from its upstream part.
public abstract partial class Component
{
	Frtbox.KeptJson _keptJson;
	static readonly HashSet<string> _ownKeys = Frtbox.KeptJson.Keys( typeof( JsonKeys ) );

	string SerializedMember( MemberDescription member )
	{
		using var targetScope = ActionGraph.PushTarget( InputDefinition.Target( typeof( GameObject ) ) );
		try
		{
			var node = member switch
			{
				FieldDescription field => Json.ToNode( field.GetValue( this ), field.FieldType ),
				PropertyDescription prop => Json.ToNode( prop.GetValue( this ), prop.PropertyType ),
				_ => null
			};
			return node?.ToJsonString() ?? "null";
		}
		catch ( System.Exception )
		{
			return null;
		}
	}
}

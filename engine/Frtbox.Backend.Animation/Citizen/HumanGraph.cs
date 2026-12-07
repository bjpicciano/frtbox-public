using System;
using System.Collections.Generic;
using Frtbox.Backend.Animation.Graph2;
using NativeEngine;
using Sandbox;
using Sandbox.Animation;

namespace Frtbox.Backend.Animation;

// Stand-in for Facepunch's human.ag, which is shipped content: a mounted file of that path wins
internal static class HumanGraph
{
	public const string ResourcePath = "models/citizen_human/animgraphs/human.ag";

	public static bool Serves( string path ) => string.Equals( path, ResourcePath, StringComparison.OrdinalIgnoreCase );

	public static GraphDefinition Build()
	{
		var definition = new GraphDefinition { Name = ResourcePath, ModelName = "models/citizen_human/human.vmdl" };
		foreach ( var p in CitizenGraph.Instance.Parameters )
		{
			GraphParameterInfo info = p.Type switch
			{
				AnimParamType.Bool => new( p.Name, GraphValueKind.Bool ) { DefaultBool = (bool)p.Default },
				AnimParamType.Int => new( p.Name, GraphValueKind.Float ) { DefaultFloat = (int)p.Default },
				AnimParamType.Float => new( p.Name, GraphValueKind.Float ) { DefaultFloat = (float)p.Default },
				AnimParamType.Vector => new( p.Name, GraphValueKind.Vector ) { DefaultVector = (Vector3)p.Default },
				AnimParamType.Enum => new( p.Name, GraphValueKind.Id ) { DefaultId = p.Options.Length > 0 ? p.Options[(byte)p.Default] : "", Options = p.Options },
				_ => null,
			};
			if ( info is not null ) definition.Parameters.Add( info );
		}

		definition.Parameters.Add( new GraphParameterInfo( "b_reload_cancel", GraphValueKind.Bool ) );
		definition.Root = new Node();
		return definition;
	}

	sealed class Node : PoseNode
	{
		public override PoseState CreateState( GraphInstance g ) => new State( g );
	}

	sealed class State : PoseState
	{
		readonly GraphState citizen;
		readonly (int Graph, ParameterValue Value)[] links;
		float pending;

		public State( GraphInstance g ) : base( g )
		{
			citizen = CitizenGraph.Instance.CreateState( g.Model );
			var list = new List<(int, ParameterValue)>();
			for ( int i = 0; i < CitizenGraph.Instance.Parameters.Count; i++ )
			{
				var index = g.Parameters.IndexOf( CitizenGraph.Instance.Parameters[i].Name );
				if ( index >= 0 ) list.Add( (index, citizen.Parameter( i )) );
			}
			links = [.. list];
		}

		public override void Reset() => pending = 0;

		public override void Update( float dt )
		{
			var values = Graph.Parameters;
			foreach ( var (index, value) in links )
			{
				var definition = value.Definition;
				switch ( definition.Type )
				{
					case AnimParamType.Bool: value.Value = values.Bool( index ); break;
					case AnimParamType.Int: value.Value = (int)MathF.Round( values.Float( index ) ); break;
					case AnimParamType.Float: value.Value = values.Float( index ); break;
					case AnimParamType.Vector: value.Value = values.Vector( index ); break;
					case AnimParamType.Enum:
						var option = Array.FindIndex( definition.Options, o => string.Equals( o, values.Id( index ), StringComparison.OrdinalIgnoreCase ) );
						// A name the citizen has no pose for leaves the pose it has, as the legacy graph refuses it
						if ( option >= 0 ) value.Value = (byte)option;
						break;
				}
			}
			pending += dt;
		}

		public override void Sample( Span<Transform> local )
		{
			citizen.Evaluate( pending, local );
			citizen.ResetTriggers();
			pending = 0;
		}
	}
}

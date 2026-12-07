using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Frtbox.Backend.Bindings;
using Frtbox.Backend.Resources;
using Sandbox.Animation;

namespace Frtbox.Backend.Animation.Graph2;

internal sealed class GraphResource( GraphDefinition definition ) : NativeResource, IHAnimGraph2
{
	public GraphDefinition Definition { get; } = definition;

	IReadOnlyList<GraphParameterInfo> Described => Definition.Parameters;

	int IHAnimGraph2.GetNumAnimationSlots() => Definition.Clips.Count;
	string IHAnimGraph2.GetAnimationSlotName( int i ) => (uint)i < (uint)Definition.Clips.Count ? Definition.Clips[i] : "";
	string IHAnimGraph2.GetVariationID() => "default";
	string IHAnimGraph2.GetModelName() => Definition.ModelName;
	int IHAnimGraph2.GetNumParameters() => Described.Count;
	string IHAnimGraph2.GetParameterName( int i ) => Parameter( i )?.Name ?? "";
	int IHAnimGraph2.GetParameterType( int i ) => (int)(Parameter( i )?.Kind ?? GraphValueKind.Unknown);
	float IHAnimGraph2.GetParameterMin( int i ) => Parameter( i )?.Min ?? 0;
	float IHAnimGraph2.GetParameterMax( int i ) => Parameter( i )?.Max ?? 0;
	int IHAnimGraph2.GetParameterOptionCount( int i ) => Parameter( i )?.Options.Count ?? 0;
	string IHAnimGraph2.GetParameterOption( int i, int option ) => Parameter( i ) is { } p && (uint)option < (uint)p.Options.Count ? p.Options[option] : "";

	GraphParameterInfo Parameter( int i ) => (uint)i < (uint)Described.Count ? Described[i] : null;
}

// Read from the .ag source, never a compiled file
internal static class GraphLibrary
{
	static readonly Dictionary<string, GraphResource> loaded = new( StringComparer.OrdinalIgnoreCase );

	public static GraphResource Load( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;
		var key = Normalize( path );

		lock ( loaded )
		{
			if ( loaded.TryGetValue( key, out var cached ) ) return cached;

			var file = ResourceRoots.Resolve( key );
			if ( file is null && HumanGraph.Serves( key ) )
			{
				var human = new GraphResource( HumanGraph.Build() );
				loaded[key] = human;
				return human;
			}

			if ( file is null )
			{
				AnimationLog.Once( $"animation: no source file for graph {key}" );
				return null;
			}

			try
			{
				var definition = AgReader.Read( key, File.ReadAllText( file ) );
				if ( definition.Unsupported.Count > 0 )
					AnimationLog.Once( $"animation: {key} uses node types this runtime doesn't play: {string.Join( ", ", definition.Unsupported )}" );

				var resource = new GraphResource( definition );
				loaded[key] = resource;
				return resource;
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException or InvalidOperationException )
			{
				AnimationLog.Once( $"animation: can't read graph {key}: {e.Message}" );
				return null;
			}
		}
	}

	static string Normalize( string path )
	{
		path = path.Replace( '\\', '/' ).TrimStart( '/' );
		var variation = path.IndexOf( ".ag+", StringComparison.OrdinalIgnoreCase );
		if ( variation >= 0 ) path = path[..(variation + 3)];
		if ( path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) path = path[..^2];
		return path;
	}
}

internal sealed class GraphResources : IResourcesStatic
{
	IHAnimGraph2 IResourcesStatic.GetAnimGraph2( string name, Guid guid ) => GraphLibrary.Load( name );
	IHAnimationGraph IResourcesStatic.GetAnimationGraph( string name, Guid guid ) => LegacyGraph.Find( name );
}

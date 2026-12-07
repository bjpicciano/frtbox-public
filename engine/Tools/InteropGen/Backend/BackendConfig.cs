using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Facepunch.InteropGen;

public enum BackendMode
{
	Native,

	Managed,
}

// Routing lives in backends.json so the upstream .def files stay unchanged.
public sealed class BackendRoute
{
	public BackendMode Mode { get; init; } = BackendMode.Native;

	public string Assembly { get; init; }

	public string Output { get; init; }

	public string Namespace { get; init; } = "Frtbox.Backend.Bindings";

	public bool IsManaged => Mode == BackendMode.Managed;

	internal static readonly BackendRoute Native = new();
}

public sealed class BackendConfig
{
	public const string FileName = "backends.json";

	public Dictionary<string, BackendRoute> Routes { get; } = new( StringComparer.OrdinalIgnoreCase );

	public string Directory { get; private set; } = ".";

	public BackendRoute For( string ident )
	{
		return Routes.TryGetValue( ident, out BackendRoute route ) ? route : BackendRoute.Native;
	}

	public static BackendConfig Load( string directory )
	{
		BackendConfig config = new() { Directory = directory };
		string path = Path.Combine( directory, FileName );
		if ( !File.Exists( path ) )
		{
			return config;
		}

		return Parse( File.ReadAllText( path ), directory );
	}

	public static BackendConfig Parse( string json, string directory = "." )
	{
		BackendConfig config = new() { Directory = directory };
		JsonDocumentOptions options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
		using JsonDocument doc = JsonDocument.Parse( json, options );

		foreach ( JsonProperty def in doc.RootElement.EnumerateObject() )
		{
			if ( def.Value.ValueKind != JsonValueKind.Object )
			{
				continue;
			}

			JsonElement e = def.Value;
			string mode = Str( e, "backend" ) ?? "native";

			BackendRoute route = new()
			{
				Mode = mode.ToLowerInvariant() switch
				{
					"managed" => BackendMode.Managed,
					"native" => BackendMode.Native,
					_ => throw new Exception( $"{FileName}: unknown backend '{mode}' for {def.Name} (expected managed or native)" )
				},
				Assembly = Str( e, "assembly" ),
				Output = Str( e, "output" ),
				Namespace = Str( e, "namespace" ) ?? "Frtbox.Backend.Bindings",
			};

			if ( route.IsManaged && (string.IsNullOrEmpty( route.Assembly ) || string.IsNullOrEmpty( route.Output )) )
			{
				throw new Exception( $"{FileName}: managed backend for {def.Name} needs \"assembly\" and \"output\"" );
			}

			config.Routes[def.Name] = route;
		}

		return config;
	}

	private static string Str( JsonElement e, string name )
	{
		return e.TryGetProperty( name, out JsonElement v ) ? v.GetString() : null;
	}
}

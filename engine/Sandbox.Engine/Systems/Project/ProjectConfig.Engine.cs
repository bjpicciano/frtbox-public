using System.Runtime.CompilerServices;
namespace Sandbox;

internal static class ProjectConfigEngineExtensions
{
	internal static Compiler.Configuration GetCompileSettings( this DataModel.ProjectConfig config )
	{
		if ( !config.TryGetMeta<Compiler.Configuration>( "Compiler", out var compilerSettings ) )
		{
			compilerSettings = new Compiler.Configuration();
		}

		compilerSettings.Clean();

		return compilerSettings;
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage( "Usage", "CA2255", Justification = "Installs engine implementations before the independent service tiers are used by game or editor code." )]
	[ModuleInitializer]
	internal static void Initialize()
	{
		ProjectDataServices.JsonOptions = static () => Json.options;
		ProjectDataServices.Serialize = static config =>
		{
			// f&rtbox: fields this version doesn't know are written back where they were, not under UnknownFields
			var json = Json.SerializeAsObject( config );
			json.Remove( nameof( DataModel.ProjectConfig.UnknownFields ) );
			foreach ( var (key, value) in config.UnknownFields ?? [] )
			{
				if ( !json.ContainsKey( key ) ) json[key] = System.Text.Json.Nodes.JsonNode.Parse( value.GetRawText() );
			}

			return json.ToJsonString( Json.options );
		};
	}
}

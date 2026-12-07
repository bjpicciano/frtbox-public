using Sandbox.Network;

namespace Frtbox;

// f&rtbox downloads no packages, so a client joining a host on this machine runs the host's project from disk. Only over loopback, so a path never leaves the machine.
internal static class LocalSessionGame
{
	internal const string Key = "frtbox.project";

	internal static Dictionary<string, string> ServerDataFor( Connection channel )
	{
		var data = Networking.ServerData;
		if ( channel is not TcpChannel { IsLoopback: true } ) return data;
		var project = Application.IsEditor ? Project.Current : (Application.GamePackage as LocalPackage)?.Project;
		if ( project?.ConfigFilePath is not { Length: > 0 } path ) return data;

		return new Dictionary<string, string>( data ) { [Key] = path };
	}

	internal static async Task FindAsync( ServerInfo msg, Connection host )
	{
		if ( msg.ServerData is null || !msg.ServerData.Remove( Key, out var path ) ) return;
		if ( Application.IsEditor || Application.IsStandalone || host is not TcpChannel { IsLoopback: true } ) return;
		if ( !Package.TryParseIdentParts( msg.GamePackage, out var ident ) || Project.FindByIdent( ident.org, ident.package ) is not null ) return;
		if ( !System.IO.File.Exists( path ) )
		{
			Log.Warning( $"The server runs {ident.org}.{ident.package} from {path}, which isn't there" );
			return;
		}

		Log.Info( $"Running {ident.org}.{ident.package} from {path}, the project the server on this machine runs" );
		LoadingScreen.Title = "Compiling";
		await Project.InitializeBuiltIn( false );
		var project = await Project.AddGameFromFile( path );
		if ( project is null ) Log.Warning( $"Couldn't load {path}" );
		else if ( project.Package.FullIdent != $"{ident.org}.{ident.package}" ) Log.Warning( $"{path} is {project.Package.FullIdent}, not the server's {ident.org}.{ident.package}" );
	}
}

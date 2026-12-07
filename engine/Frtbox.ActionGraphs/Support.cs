using Facepunch.ActionGraphs;

namespace Frtbox.ActionGraphs;

// ActionGraph's runtime is proprietary: graphs are kept but inert, and this tells the user so.
public static class ActionGraphSupport
{
	public const string WarningPrefix = "ActionGraph is not supported";

	private static readonly HashSet<string> Warned = new( StringComparer.OrdinalIgnoreCase );
	private static readonly Lock WarnedLock = new();

	public static event Action<string>? Warning;

	public static void ReportGraphFound( ISourceLocation? location )
	{
		var where = location?.ToString();
		if ( string.IsNullOrWhiteSpace( where ) ) where = "an unknown asset";

		Report( where, $"{WarningPrefix}: {where} contains action graphs. They are kept as they are and saved back unchanged, but do nothing when run." );
	}

	public static void ReportGraphCreated()
	{
		Report( "created", $"{WarningPrefix}: a graph built by code or a tool (such as the Hammer map importer) is empty and does nothing." );
	}

	public static void ReportEditorUnavailable( string where )
	{
		Report( $"editor:{where}", $"{WarningPrefix}: the graph editor is unavailable, so {where} cannot be opened. Its graph data is kept and saved back unchanged." );
	}

	public static void ResetWarnings()
	{
		lock ( WarnedLock ) Warned.Clear();
	}

	private static void Report( string key, string message )
	{
		lock ( WarnedLock )
		{
			if ( !Warned.Add( key ) ) return;
		}

		if ( Warning is { } handler ) handler( message );
		else Console.Error.WriteLine( message );
	}
}

public sealed class ActionGraphSupportException : NotSupportedException
{
	private ActionGraphSupportException( string message ) : base( message )
	{
	}

	internal static ActionGraphSupportException Create() =>
		new( $"{ActionGraphSupport.WarningPrefix}: graphs cannot be compiled or run." );
}

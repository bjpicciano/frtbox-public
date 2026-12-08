using System.Text;
using System.Text.RegularExpressions;
using static Facepunch.Constants;

namespace Facepunch.Frtbox;

// Names and line counts only, and only against strip-upstream's commit: it cannot hold the replaced shaders, whose upstream text nobody here may open.
internal static partial class UpstreamDiff
{
	public const string ListPath = "engine/Tests/UpstreamDifferences.txt";
	const string Update = "dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj -- upstream-diff --update-list";

	internal static ExitCode Run( bool update )
	{
		var (passed, summary, details) = Compare( Directory.GetCurrentDirectory(), update );
		foreach ( var line in details ) Log.Error( line );
		if ( passed ) Log.Info( summary );
		else Log.Error( summary );
		return passed ? ExitCode.Success : ExitCode.Failure;
	}

	internal static (bool Passed, string Summary, List<string> Details) Compare( string directory, bool update = false )
	{
		try { return CompareIn( directory, update ); }
		catch ( Exception e ) when ( e is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception )
		{
			return (false, $"upstream-diff: {e.Message.Split( '\n' )[0].Trim()}", []);
		}
	}

	static (bool Passed, string Summary, List<string> Details) CompareIn( string directory, bool update )
	{
		const string NoHistory = "upstream-diff: no history here holds strip-upstream's commit (a shallow clone or a source archive), so nothing was compared";
		// A source archive has no repository to ask; inside one, every failure of git is the step's
		var inRepository = false;
		for ( var folder = new DirectoryInfo( directory ); folder is not null && !inRepository; folder = folder.Parent )
			inRepository = Path.Exists( Path.Combine( folder.FullName, ".git" ) );
		if ( !inRepository ) return (true, NoHistory, []);

		var root = RemovedUpstreamPaths.Git( directory, null, null, "rev-parse", "--show-toplevel" ).Trim();
		var stripped = Stripped( root );
		if ( stripped is null ) return (true, NoHistory, []);
		var now = Differences( root, stripped );

		var counted = now.Values.Select( x => x.Split( '\t' ) ).ToList();
		var summary = $"upstream-diff: {now.Count} upstream files differ from {stripped[..10]}, +{counted.Sum( x => Count( x[0] ) )} -{counted.Sum( x => Count( x[1] ) )} lines";
		var list = Path.Combine( root, ListPath );

		var unremoved = now.Where( x => x.Value.EndsWith( "\tdeleted", StringComparison.Ordinal ) ).Select( x => x.Key ).ToList();
		if ( unremoved.Count > 0 )
		{
			var deleted = new List<string> { $"upstream-diff: this tree deletes {unremoved.Count} upstream file(s) that RemovedUpstreamPaths doesn't name, so a merge stops on a modify/delete conflict whenever upstream edits one:" };
			deleted.AddRange( unremoved.Select( x => $"  {x}" ) );
			deleted.Add( "Put back a file deleted by mistake or moved; change it in place. Only if it must go: add it, or a folder holding it, to RemovedUpstreamPaths (and take it out of Kept) with the reason it goes; upstream's edits to it then stop arriving." );
			return (false, summary, deleted);
		}

		if ( update )
		{
			File.WriteAllText( list, string.Concat( now.Select( x => $"{x.Key}\t{x.Value}\n" ) ), new UTF8Encoding( false ) );
			return (true, $"{summary}; recorded in {ListPath}", []);
		}

		var recorded = new Dictionary<string, string>( StringComparer.Ordinal );
		foreach ( var fields in File.Exists( list ) ? File.ReadLines( list ).Where( x => x.Length > 0 ).Select( x => x.Split( '\t', 2 ) ) : [] )
		{
			if ( !recorded.TryAdd( fields[0], fields.Length > 1 ? fields[1] : "" ) )
				return (false, $"upstream-diff: {ListPath} lists {fields[0]} more than once; run {Update}", []);
		}
		var differing = now.Keys.Union( recorded.Keys ).Where( x => now.GetValueOrDefault( x ) != recorded.GetValueOrDefault( x ) ).Order( StringComparer.Ordinal ).ToList();
		if ( differing.Count == 0 ) return (true, summary, []);

		var grew = differing.Where( x => Size( now.GetValueOrDefault( x ) ) >= Size( recorded.GetValueOrDefault( x ) ) ).ToList();
		var details = new List<string> { $"upstream-diff: the upstream files this tree changes differ from {ListPath} in {differing.Count} file(s):" };
		details.AddRange( differing.Select( x => $"  {x}: recorded {Show( recorded.GetValueOrDefault( x ) )}, now {Show( now.GetValueOrDefault( x ) )}" ) );
		if ( grew.Count > 0 )
		{
			details.Add( "Can the change live in a file of ours instead (a Frtbox folder of that project, the generator or a backend), with at most a line or two left in upstream's file? Upstream's files stay as upstream wrote them so its updates keep merging." );
			details.Add( $"Only if it must be in upstream's file: run {Update} and commit the list with the change." );
		}
		if ( grew.Count < differing.Count )
			details.Add( $"A difference that shrank or went away is the welcome direction: run {Update} and commit the list with the change." );
		return (false, summary, details);
	}

	// The commit strip-upstream makes: its one parent is the upstream commit its subject names. The last one merged is on our first-parent line, as a merge's later parent or, before any merge, as our first commit's parent; dates can't tell, since rewriting history renews them.
	static string Stripped( string root )
	{
		var stripped = new HashSet<string>( StringComparer.Ordinal );
		foreach ( var line in RemovedUpstreamPaths.Git( root, null, null, "log", "-E", $"--grep={StrippedSubject()}", "--format=%H%x09%P%x09%s", "HEAD" ).Split( '\n', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var fields = line.Split( '\t' );
			var named = StrippedSubject().Match( fields[2] );
			if ( named.Success && fields[1].Length > 0 && !fields[1].Contains( ' ' ) && fields[1].StartsWith( named.Groups[1].Value, StringComparison.Ordinal ) ) stripped.Add( fields[0] );
		}
		if ( stripped.Count == 0 ) return null;

		foreach ( var line in RemovedUpstreamPaths.Git( root, null, null, "rev-list", "--first-parent", "--parents", "HEAD" ).Split( '\n', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var commits = line.Split( ' ' );
			if ( stripped.Contains( commits[0] ) ) return commits[0];
			if ( commits.Skip( 2 ).FirstOrDefault( stripped.Contains ) is { } merged ) return merged;
		}
		return null;
	}

	static SortedDictionary<string, string> Differences( string root, string stripped )
	{
		var differences = new SortedDictionary<string, string>( StringComparer.Ordinal );
		// -z: "added\tremoved\tpath" per entry, "-" for a binary file
		foreach ( var entry in RemovedUpstreamPaths.Git( root, null, null, "diff", "-z", "--no-renames", "--diff-algorithm=myers", "--no-ext-diff", "--no-textconv", "--numstat", "--diff-filter=MDT", stripped ).Split( '\0', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var fields = entry.Split( '\t', 3 );
			differences[fields[2]] = $"{fields[0]}\t{fields[1]}";
		}
		// A deletion the removed list covers is recorded there alone
		foreach ( var path in RemovedUpstreamPaths.Git( root, null, null, "diff", "-z", "--no-renames", "--name-only", "--diff-filter=D", stripped ).Split( '\0', StringSplitOptions.RemoveEmptyEntries ) )
		{
			if ( RemovedUpstreamPaths.Covers( RemovedUpstreamPaths.Paths, RemovedUpstreamPaths.Kept, path ) ) differences.Remove( path );
			else differences[path] += "\tdeleted";
		}
		return differences;
	}

	static int Count( string field ) => int.TryParse( field, out var n ) ? n : 0;

	static int Size( string value ) => value is null ? 0 : value.Split( '\t' ).Take( 2 ).Sum( Count );

	static string Show( string value ) => value?.Split( '\t' ) switch
	{
		null => "no difference",
		[var added, var removed, .. var rest] => $"+{added} -{removed}{(rest.Length > 0 ? $" ({string.Join( ' ', rest )})" : "")}",
		var other => string.Join( ' ', other ),
	};

	[GeneratedRegex( "^Upstream ([0-9a-f]{7,40}) without the paths f&rtbox removes or replaces$" )]
	private static partial Regex StrippedSubject();
}

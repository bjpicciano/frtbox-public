using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace Facepunch.Frtbox;

// Self-contained: Sandbox.Test.Unit compiles it in.
internal static class ExpectedFailures
{
	public const string Folder = "engine/Tests/ExpectedFailures";

	public const string ContentMarker = "needs content:";

	public static string Suite( string project ) =>
		project.StartsWith( "Sandbox.Test." ) ? project["Sandbox.Test.".Length..] : project.StartsWith( "Frtbox.Test." ) ? project["Frtbox.Test.".Length..] : project;

	public static bool IsFlaky( string reason ) => reason.StartsWith( "flaky", StringComparison.OrdinalIgnoreCase );

	public static (string Name, string Reason) ParseLine( string raw )
	{
		var line = raw.TrimEnd();
		if ( line.Length == 0 || line.StartsWith( '#' ) ) return (null, null);
		int message = line.LastIndexOf( " # message: ", StringComparison.Ordinal );
		if ( message >= 0 ) line = line[..message];
		int split = line.LastIndexOf( " # ", StringComparison.Ordinal );
		return split < 0 ? (line.Trim(), "") : (line[..split].Trim(), line[(split + 3)..]);
	}

	public static (Dictionary<string, (string File, string Reason)> Listed, List<string> Errors) Load( string root, string suite )
	{
		var listed = new Dictionary<string, (string File, string Reason)>( StringComparer.Ordinal );
		var errors = new List<string>();
		var folder = Path.Combine( root, Folder );
		if ( !Directory.Exists( folder ) ) return (listed, errors);

		foreach ( var file in Directory.GetFiles( folder, $"{suite}.*.txt" ).Order( StringComparer.Ordinal ) )
		{
			var fileName = Path.GetFileName( file );
			foreach ( var raw in File.ReadAllLines( file ) )
			{
				var (name, reason) = ParseLine( raw );
				if ( name is null ) continue;
				if ( listed.TryGetValue( name, out var first ) )
				{
					errors.Add( $"{name} is listed in both {first.File} and {fileName}" );
					continue;
				}
				listed[name] = (fileName, reason);
			}
		}
		return (listed, errors);
	}

	// A data row can't be filtered out alone, so a marked row still runs.
	public static List<string> ContentSkips( Dictionary<string, (string File, string Reason)> listed ) =>
		listed.Where( x => x.Value.Reason.StartsWith( ContentMarker, StringComparison.OrdinalIgnoreCase ) && !x.Key.Contains( '(' ) ).Select( x => x.Key ).Order( StringComparer.Ordinal ).ToList();

	public static string ExcludeFilter( IEnumerable<string> names ) => string.Join( "&", names.Select( x => $"FullyQualifiedName!={EscapeFilterValue( x )}" ) );

	public static string EscapeFilterValue( string value )
	{
		var sb = new StringBuilder( value.Length );
		foreach ( var c in value )
		{
			if ( c is '\\' or '(' or ')' or '&' or '|' or '=' or '!' or '~' ) sb.Append( '\\' );
			sb.Append( c );
		}
		return sb.ToString();
	}

	public static (Dictionary<string, bool> Results, bool Completed) Read( string trx )
	{
		var results = new Dictionary<string, bool>( StringComparer.Ordinal );
		if ( !File.Exists( trx ) ) return (results, false);

		var doc = XDocument.Load( trx );
		XNamespace ns = doc.Root.Name.Namespace;
		var classes = doc.Descendants( ns + "UnitTest" ).ToDictionary( x => (string)x.Attribute( "id" ), x => (string)x.Element( ns + "TestMethod" )?.Attribute( "className" ) );
		foreach ( var result in doc.Descendants( ns + "UnitTestResult" ) )
		{
			var outcome = (string)result.Attribute( "outcome" );
			if ( outcome is "NotExecuted" or "Inconclusive" ) continue;
			classes.TryGetValue( (string)result.Attribute( "testId" ), out var className );
			var name = $"{className}.{(string)result.Attribute( "testName" )}";
			var passed = outcome == "Passed";
			results[name] = results.TryGetValue( name, out var earlier ) ? earlier && passed : passed;
		}

		var summary = (string)doc.Descendants( ns + "ResultSummary" ).FirstOrDefault()?.Attribute( "outcome" );
		return (results, summary is not ("Aborted" or "Error"));
	}

	public sealed record Verdict( bool Success, List<string> Unexpected, List<string> NowPassing, List<string> Missing );

	public static Verdict Check( Dictionary<string, bool> results, Dictionary<string, (string File, string Reason)> listed, bool filtered )
	{
		var unexpected = results.Where( x => !x.Value && !listed.ContainsKey( x.Key ) ).Select( x => x.Key ).Order( StringComparer.Ordinal ).ToList();
		var nowPassing = results.Where( x => x.Value && listed.TryGetValue( x.Key, out var entry ) && !IsFlaky( entry.Reason ) ).Select( x => x.Key ).Order( StringComparer.Ordinal ).ToList();
		var missing = filtered ? [] : listed.Keys.Where( x => !results.ContainsKey( x ) ).Order( StringComparer.Ordinal ).ToList();
		return new( unexpected.Count == 0 && nowPassing.Count == 0 && missing.Count == 0, unexpected, nowPassing, missing );
	}

	public static string RemoveLines( string text, IReadOnlySet<string> names, List<string> removed )
	{
		var sb = new StringBuilder( text.Length );
		int start = 0;
		while ( start < text.Length )
		{
			int end = text.IndexOf( '\n', start );
			end = end < 0 ? text.Length : end + 1;
			var line = text[start..end];
			var name = ParseLine( line.TrimEnd( '\n', '\r' ) ).Name;
			if ( name is not null && names.Contains( name ) ) removed.Add( name );
			else sb.Append( line );
			start = end;
		}
		return sb.ToString();
	}

	public static Dictionary<string, List<string>> Remove( string root, string suite, IEnumerable<string> names )
	{
		var set = names.ToHashSet( StringComparer.Ordinal );
		var removed = new Dictionary<string, List<string>>( StringComparer.Ordinal );
		var folder = Path.Combine( root, Folder );
		if ( set.Count == 0 || !Directory.Exists( folder ) ) return removed;

		foreach ( var file in Directory.GetFiles( folder, $"{suite}.*.txt" ).Order( StringComparer.Ordinal ) )
		{
			var bytes = File.ReadAllBytes( file );
			bool bom = bytes is [0xEF, 0xBB, 0xBF, ..];
			var text = Encoding.UTF8.GetString( bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0) );
			var lines = new List<string>();
			var kept = RemoveLines( text, set, lines );
			if ( lines.Count == 0 ) continue;
			File.WriteAllText( file, kept, new UTF8Encoding( bom ) );
			removed[Path.GetFileName( file )] = lines;
		}
		return removed;
	}
}

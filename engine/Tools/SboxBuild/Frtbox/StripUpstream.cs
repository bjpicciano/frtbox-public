using static Facepunch.Constants;

namespace Facepunch.Frtbox;

internal static class StripUpstream
{
	internal static ExitCode Run( string upstream )
	{
		try
		{
			var outcome = RemovedUpstreamPaths.Strip( Directory.GetCurrentDirectory(), upstream, RemovedUpstreamPaths.Paths, ReplacedUpstreamPaths.Paths, ValveMarks(), RemovedUpstreamPaths.Kept );
			var target = outcome.Upstream;

			foreach ( var path in outcome.UnmarkedUpstream )
				Log.Warning( $"Upstream's {path} no longer carries Valve's copyright line ({RuleId}, by git grep): take upstream's file in place of ours and drop it from ReplacedUpstreamPaths" );

			if ( outcome.ChangedUpstream.Count > 0 )
			{
				Log.Warning( $"Upstream changed {outcome.ChangedUpstream.Count} path(s) we replace since {outcome.Fork[..10]}; ours stay and theirs is left out. Someone should look at what upstream changed there, from its log, not its text:" );
				foreach ( var path in outcome.ChangedUpstream ) Log.Warning( $"  {path}" );
			}
			if ( outcome.MovedUpstream.Count > 0 )
			{
				Log.Warning( $"Upstream moved {outcome.MovedUpstream.Count} path(s) we replace; its text at the new path is left out as well. After the merge, move ours there (git mv) and rename them in ReplacedUpstreamPaths:" );
				foreach ( var (from, to) in outcome.MovedUpstream ) Log.Warning( $"  {from} -> {to}" );
			}

			Log.Info( $"Upstream {upstream} ({target[..10]}) without the paths f&rtbox removes or replaces: {outcome.Commit}" );
			Log.Info( $"Merge it: git merge --no-ff {outcome.Commit[..12]}, naming {upstream} {target[..10]} in the message" );
			Console.WriteLine( outcome.Commit );
			return ExitCode.Success;
		}
		catch ( Exception e ) when ( e is InvalidOperationException or TimeoutException or IOException or System.Text.Json.JsonException )
		{
			Log.Error( $"strip-upstream failed: {e.Message}" );
			return ExitCode.Failure;
		}
	}

	// The audit's rule for Valve's header, its id in two parts: written whole, the id is a line the rule itself matches
	const string Holder = "valve";
	const string RuleId = "copyright." + Holder;

	static string[] ValveMarks()
	{
		var path = Path.Combine( Directory.GetCurrentDirectory(), "engine", "Tools", "FrtboxAudit", "rules.json" );
		using var rules = System.Text.Json.JsonDocument.Parse( File.ReadAllText( path ), new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true } );
		foreach ( var rule in rules.RootElement.GetProperty( "rules" ).EnumerateArray() )
		{
			if ( rule.TryGetProperty( "id", out var id ) && id.GetString() == RuleId )
				return [.. rule.GetProperty( "regex" ).EnumerateArray().Select( r => r.GetString() )];
		}
		throw new InvalidOperationException( $"{path} has no {RuleId} rule" );
	}
}

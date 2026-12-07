using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Frtbox.Audit;

// A trigger only asks for review: verdicts come from reviewed entries, never from the header prose, because wording heuristics fail both ways.
sealed class CopyrightReviewRule : TextRule
{
	static readonly Regex Leader = new( @"^[ \t]*(?:/{2,}[/!<]*|/\*+!?|\*+(?!/)|#+(?=\s|$)|;+|-{2,}(?!>)|<!--|rem(?=\s|$))", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant );
	static readonly Regex Closer = new( @"(?:\*+/|-->)[ \t]*$", RegexOptions.Multiline );

	readonly Regex[] triggers, skip;
	readonly (Regex Regex, string Label)[] hints;
	readonly Glob[] reviewed;

	public ConcurrentDictionary<string, byte> Triggered { get; } = new( StringComparer.Ordinal );

	public CopyrightReviewRule( RuleDef def, RuleSet set ) : base( def )
	{
		triggers = def.Regex.Select( r => Compile( r, true ) ).ToArray();
		skip = def.SkipLineIf.Select( r => Compile( r, true ) ).ToArray();
		hints = def.LicenseHints.Select( kv => (Compile( kv.Key, true ), kv.Value) ).ToArray();
		reviewed = def.Reviewed.Where( e => Problem( e, set ) is null ).Select( e => new Glob( e.Path ) ).ToArray();
	}

	public static string? Problem( ReviewedHeader e, RuleSet set )
	{
		if ( string.IsNullOrWhiteSpace( e.Path ) || string.IsNullOrWhiteSpace( e.License ) || string.IsNullOrWhiteSpace( e.Evidence ) ) return "needs path, license and evidence";
		if ( !Glob.IsSpecific( e.Path ) ) return "is too broad: give files by their path from the root, or a folder at least three literal levels deep";
		if ( !set.IsOpenLicense( e.License ) ) return $"has license '{e.License}', which is not on openLicenses";
		return null;
	}

	public IEnumerable<Finding> LedgerProblems( RuleSet set, string rulesPath ) =>
		from e in Def.Reviewed
		let problem = Problem( e, set )
		where problem is not null
		select new Finding( Def.Id, Severity.Error, rulesPath, set.LineOf( Def.Id, e.Path ), $"reviewed entry '{e.Path}' {problem}", null );

	static string Unwrap( string header )
	{
		var text = header.Replace( '\r', ' ' );
		foreach ( var r in new[] { Leader, Closer } ) text = r.Replace( text, m => new string( ' ', m.Length ) );
		return text;
	}

	public override void Check( TextFile file, CompiledScope scope, List<Finding> output )
	{
		int headerEnd = file.LineCount > Def.HeaderLines ? file.OffsetOfLine( Def.HeaderLines + 1 ) : file.Text.Length;
		var header = Unwrap( file.Text[..headerEnd] );
		bool program = file.Lang is Lang.CSharp or Lang.CFamily or Lang.Hash or Lang.Bat;

		var found = new List<Match>();
		foreach ( var regex in triggers )
		{
			foreach ( Match m in regex.Matches( header ) )
			{
				if ( program && file.Contexts[m.Index] == Ctx.Code ) continue;
				int line = file.LineOf( m.Index );
				if ( skip.Any( s => s.IsMatch( file.Line( line ) ) ) ) continue;
				if ( output.Any( f => f.Line == line && f.Path == file.Path && Def.SkipIfFlaggedBy.Contains( f.RuleId ) ) ) continue;
				found.Add( m );
			}
		}
		if ( found.Count == 0 ) return;

		Triggered[file.Path] = 0;
		if ( reviewed.Any( g => g.IsMatch( file.Path ) ) ) return;

		found.Sort( ( a, b ) => a.Index.CompareTo( b.Index ) );
		int at = file.LineOf( found[0].Index );
		var words = found.Select( m => $"\"{Regex.Replace( m.Value, @"\s+", " " )}\"" ).Distinct( StringComparer.OrdinalIgnoreCase ).Take( 4 );
		var mentioned = hints.Select( h => h.Regex.Match( header ) is { Success: true } m ? m.Groups["spdx"].Success ? m.Groups["spdx"].Value.Trim() : h.Label : null )
			.Where( h => !string.IsNullOrEmpty( h ) ).Distinct().ToList();
		var message = ( Def.Message ?? "{match} with no reviewed license verdict{hint}" )
			.Replace( "{match}", string.Join( ", ", words ) )
			.Replace( "{hint}", mentioned.Count == 0 ? "" : $" (the header mentions {string.Join( ", ", mentioned )}; a hint, not a verdict)" );
		output.Add( new Finding( Def.Id, Def.Severity, file.Path, at, message, Evidence( file.Line( at ) ) ) );
	}
}

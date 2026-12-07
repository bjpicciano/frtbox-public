using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Frtbox.Audit;

public static class Report
{
	static string Sev( Severity s ) => s == Severity.Error ? "error" : "warning";

	static string Location( Finding f ) => f.Line > 0 ? $"{f.Path}:{f.Line}" : f.Path;

	public static List<RuleDef> RulesFor( RuleSet rules, string mode ) =>
		rules.Rules.Where( r => r.Kind.StartsWith( "build-" ) == ( mode == "build" ) ).ToList();

	public static string Text( string mode, string target, int files, IReadOnlyList<RuleDef> rules, IReadOnlyList<Finding> findings, int limit, int known = 0 )
	{
		var sb = new StringBuilder();
		Header( sb, mode, target, files, findings, known );
		foreach ( var rule in rules )
		{
			var list = findings.Where( f => f.RuleId == rule.Id ).ToList();
			if ( list.Count == 0 ) continue;
			sb.AppendLine();
			sb.AppendLine( $"{rule.Id}  [{Sev( rule.Severity )}]  {list.Count} finding{( list.Count == 1 ? "" : "s" )}" );
			sb.AppendLine( $"  {rule.Explanation}" );
			var shown = limit > 0 ? list.Take( limit ) : list;
			foreach ( var f in shown )
			{
				var sev = f.Severity != rule.Severity ? $"[{Sev( f.Severity )}] " : "";
				sb.AppendLine( $"  {Location( f )}  {sev}{f.Message}" );
				if ( f.Evidence is not null ) sb.AppendLine( $"      {f.Evidence}" );
			}
			if ( limit > 0 && list.Count > limit ) sb.AppendLine( $"  ... and {list.Count - limit} more (--limit 0 shows all)" );
		}
		return sb.ToString();
	}

	public static string Summary( string mode, string target, int files, IReadOnlyList<RuleDef> rules, IReadOnlyList<Finding> findings, int known = 0 )
	{
		var sb = new StringBuilder();
		Header( sb, mode, target, files, findings, known );
		sb.AppendLine();
		int width = Math.Max( 4, rules.Select( r => r.Id.Length ).DefaultIfEmpty( 4 ).Max() );
		sb.AppendLine( $"{"rule".PadRight( width )}  {"errors",7}  {"warnings",8}" );
		foreach ( var rule in rules )
		{
			int errors = findings.Count( f => f.RuleId == rule.Id && f.Severity == Severity.Error );
			int warnings = findings.Count( f => f.RuleId == rule.Id && f.Severity == Severity.Warning );
			sb.AppendLine( $"{rule.Id.PadRight( width )}  {errors,7}  {warnings,8}" );
		}
		return sb.ToString();
	}

	static void Header( StringBuilder sb, string mode, string target, int files, IReadOnlyList<Finding> findings, int known )
	{
		int errors = findings.Count( f => f.Severity == Severity.Error );
		int warnings = findings.Count - errors;
		sb.AppendLine( $"frtbox audit ({mode}): {target}, {files} files checked" );
		var fresh = known > 0 ? " new" : "";
		sb.AppendLine( errors == 0 ? $"PASS: no{fresh} violations, {warnings}{fresh} warnings" : $"FAIL: {errors}{fresh} violations, {warnings}{fresh} warnings" );
		if ( known > 0 ) sb.AppendLine( $"{known} findings already in the baseline are not shown" );
	}

	public static string Json( string mode, string target, int files, IReadOnlyList<RuleDef> rules, IReadOnlyList<Finding> findings, int known = 0 )
	{
		var doc = new
		{
			mode,
			target,
			filesChecked = files,
			errors = findings.Count( f => f.Severity == Severity.Error ),
			warnings = findings.Count( f => f.Severity == Severity.Warning ),
			baselineKnown = known,
			rules = rules.Select( r => new
			{
				id = r.Id,
				severity = Sev( r.Severity ),
				explanation = r.Explanation,
				errors = findings.Count( f => f.RuleId == r.Id && f.Severity == Severity.Error ),
				warnings = findings.Count( f => f.RuleId == r.Id && f.Severity == Severity.Warning ),
			} ),
			findings = findings.Select( f => new { rule = f.RuleId, severity = Sev( f.Severity ), path = f.Path, line = f.Line, message = f.Message, evidence = f.Evidence } ),
		};
		return JsonSerializer.Serialize( doc, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping } );
	}
}

// Keyed by rule, path and evidence line, not line number, so edits that move lines do not make old findings look new.
public static class Baseline
{
	static string Key( string rule, string path, int line, string message, string? evidence ) =>
		string.Join( '\u0001', rule, path, line > 0 && evidence is not null ? evidence : message );

	public static List<Finding> NewSince( IReadOnlyList<Finding> current, string baselineJson )
	{
		using var doc = JsonDocument.Parse( baselineJson );
		if ( !doc.RootElement.TryGetProperty( "findings", out var list ) || list.ValueKind != JsonValueKind.Array )
			throw new InvalidDataException( "baseline is not a --json report (no findings array)" );

		var known = new Dictionary<string, int>( StringComparer.Ordinal );
		foreach ( var f in list.EnumerateArray() )
		{
			string S( string name ) => f.TryGetProperty( name, out var v ) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
			int line = f.TryGetProperty( "line", out var l ) && l.TryGetInt32( out var n ) ? n : 0;
			var evidence = f.TryGetProperty( "evidence", out var e ) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
			var key = Key( S( "rule" ), S( "path" ), line, S( "message" ), evidence );
			known[key] = known.GetValueOrDefault( key ) + 1;
		}

		var fresh = new List<Finding>();
		foreach ( var f in current )
		{
			var key = Key( f.RuleId, f.Path, f.Line, f.Message, f.Evidence );
			if ( known.TryGetValue( key, out var count ) && count > 0 ) known[key] = count - 1;
			else fresh.Add( f );
		}
		return fresh;
	}
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Frtbox.Backend;

internal static class Reports
{
	private static readonly object Sync = new();
	private static bool changed;
	private static System.Threading.Timer timer;

	public const string Unimplemented = "unimplemented";
	public const string DeadObject = "dead object";
	public const string EmptyResource = "invalid resource handle";
	public const string Faulted = "faulted";

	// The files are rewritten a few seconds later, so a process that is killed rather than exiting still leaves a report
	public static void Changed()
	{
		if ( changed || Runtime.PlayersBuild ) return;
		changed = true;
		if ( timer != null ) return;

		lock ( Sync )
		{
			timer ??= new System.Threading.Timer( _ => { if ( changed ) WriteAll(); }, null, 5000, 5000 );
		}
	}

	public sealed record Entry( string Def, string Group, string Member, string Problem, long Calls, string Source, string Detail = "" );

	public static List<Entry> Entries( BindingSet set )
	{
		var list = new List<Entry>();
		foreach ( var b in set.Bindings )
		{
			void Add( string problem, long calls, string detail = "" )
			{
				if ( calls > 0 ) list.Add( new( set.Ident, b.Group, b.Name, problem, calls, b.Source, detail ) );
			}

			Add( Unimplemented, set.UnimplementedCalls( b.Id ) );
			Add( DeadObject, set.DeadObjectCalls( b.Id ) );
			Add( EmptyResource, set.EmptyResourceCalls( b.Id ) );
			Add( Faulted, set.Faults( b.Id ), set.FirstFault[b.Id] ?? "" );
		}

		return list;
	}

	public static string Markdown( IEnumerable<Entry> entries, string heading, int limitPerGroup = int.MaxValue )
	{
		var sb = new StringBuilder();
		sb.AppendLine( "# Backend missing calls" );
		sb.AppendLine();
		sb.AppendLine( $"{heading}. Calls that ran a generated stub (unimplemented), went to a freed or foreign handle (dead object), went through an invalid resource handle, or threw (faulted)." );
		sb.AppendLine();

		foreach ( var def in entries.GroupBy( e => e.Def ).OrderBy( g => g.Key, StringComparer.Ordinal ) )
		{
			int unimplemented = def.Count( e => e.Problem == Unimplemented );
			sb.AppendLine( $"## {def.Key}: {unimplemented} unimplemented members called, {def.Sum( e => e.Calls )} calls" );
			sb.AppendLine();

			foreach ( var group in def.GroupBy( e => e.Group ).OrderByDescending( g => g.Sum( e => e.Calls ) ).ThenBy( g => g.Key, StringComparer.Ordinal ) )
			{
				sb.AppendLine( $"### {group.Key}: {group.Count()} members, {group.Sum( e => e.Calls )} calls" );
				sb.AppendLine();
				sb.AppendLine( "| Calls | Member | Problem | Def |" );
				sb.AppendLine( "|---:|---|---|---|" );

				foreach ( var e in group.OrderByDescending( e => e.Calls ).ThenBy( e => e.Member, StringComparer.Ordinal ).Take( limitPerGroup ) )
				{
					var problem = string.IsNullOrEmpty( e.Detail ) ? e.Problem : $"{e.Problem} ({e.Detail})";
					sb.AppendLine( $"| {e.Calls} | {e.Member} | {problem.Replace( "|", "\\|" ).Replace( "\n", " " )} | {e.Source} |" );
				}

				sb.AppendLine();
			}
		}

		return sb.ToString();
	}

	public static string Markdown( IEnumerable<BindingSet> sets, int limitPerGroup = int.MaxValue )
	{
		return Markdown( sets.SelectMany( Entries ), $"{Name} ({Environment.ProcessId}), {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC", limitPerGroup );
	}

	const string TsvHeader = "def\tsubsystem\tmember\tproblem\tcalls\tsource\tdetail";

	public static string Tsv( IEnumerable<Entry> entries )
	{
		static string Clean( string s ) => (s ?? "").Replace( '\t', ' ' ).Replace( '\n', ' ' ).Replace( '\r', ' ' );

		var sb = new StringBuilder();
		sb.AppendLine( TsvHeader );
		foreach ( var e in entries )
		{
			sb.AppendLine( $"{Clean( e.Def )}\t{Clean( e.Group )}\t{Clean( e.Member )}\t{e.Problem}\t{e.Calls}\t{Clean( e.Source )}\t{Clean( e.Detail )}" );
		}

		return sb.ToString();
	}

	public static string Tsv( IEnumerable<BindingSet> sets ) => Tsv( sets.SelectMany( Entries ) );

	private static string directory;

	// Read once: code that changes directory later doesn't move the reports
	public static string Directory => directory ??= Environment.GetEnvironmentVariable( "FRTBOX_REPORT_DIR" ) is { Length: > 0 } dir ? dir : Path.Combine( Environment.CurrentDirectory, "logs" );

	private static string name;

	public static string Name => name ??= ReadName();

	private static string ReadName()
	{
		if ( Environment.GetEnvironmentVariable( "FRTBOX_REPORT_NAME" ) is { Length: > 0 } set ) return set;

		var entry = Assembly.GetEntryAssembly()?.GetName().Name;
		if ( entry is null || entry.StartsWith( "testhost", StringComparison.OrdinalIgnoreCase ) )
		{
			var tests = AppDomain.CurrentDomain.GetAssemblies().Select( a => a.GetName().Name )
				.FirstOrDefault( n => n.Contains( ".Test.", StringComparison.Ordinal ) || n.EndsWith( ".Tests", StringComparison.Ordinal ) );
			if ( tests is not null ) return tests;
		}

		return entry ?? Process.GetCurrentProcess().ProcessName;
	}

	public static void WriteAll()
	{
		if ( Runtime.PlayersBuild ) return;

		lock ( Sync )
		{
			changed = false;
			try
			{
				var sets = Runtime.Sets;
				if ( sets.Count == 0 ) return;

				var dir = Directory;
				System.IO.Directory.CreateDirectory( dir );

				var file = Path.Combine( dir, $"backend-missing.{Name}.{Environment.ProcessId}" );
				File.WriteAllText( file + ".md", Markdown( sets ) );
				File.WriteAllText( file + ".tsv", Tsv( sets ) );
			}
			catch ( Exception e )
			{
				Console.Error.WriteLine( $"Backend: couldn't write the missing-call report: {e.Message}" );
			}
		}
	}

	[Sandbox.ConCmd( "backend_missing", Help = "List backend members called without an implementation, and write logs/backend-missing.*" )]
	internal static void PrintMissing()
	{
		WriteAll();
		foreach ( var line in Markdown( Runtime.Sets, 10 ).Split( '\n' ) )
		{
			Console.WriteLine( line.TrimEnd( '\r' ) );
		}

		Runtime.Diagnostic( $"Full report in {Directory}" );
	}

	[Sandbox.ConCmd( "backend_coverage", Help = "Print how many native members the backend implements, per binding set" )]
	internal static void PrintCoverage()
	{
		Runtime.Log( Coverage.Summary( Runtime.Sets ) );
	}

	private static bool commandsRegistered;

	public static void RegisterCommands()
	{
		if ( commandsRegistered ) return;
		commandsRegistered = true;
		Sandbox.ConVarSystem.AddAssembly( typeof( Reports ).Assembly, "engine" );
	}
}

using static Facepunch.Constants;
using System.Text.RegularExpressions;

namespace Facepunch.Steps;

internal static partial class BackendChecks
{
	// For a binding set the managed backend serves, a wrapper's __N field holds a managed function pointer, so an upstream test that assigns an [UnmanagedCallersOnly] fake to it fails to compile with an opaque error: find them first and say how to translate.
	internal static ExitCode CheckTestFakes()
	{
		var root = Directory.GetCurrentDirectory();
		var tests = Path.Combine( root, "engine", "Tests" );

		var managedFields = new HashSet<string>( StringComparer.Ordinal );
		foreach ( var file in Directory.GetFiles( Path.Combine( root, "engine" ), "Interop.*.cs", SearchOption.AllDirectories ) )
		{
			if ( file.Contains( $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}" ) ) continue;
			foreach ( Match m in ManagedField().Matches( File.ReadAllText( file ) ) ) managedFields.Add( m.Groups["field"].Value );
		}

		var files = Directory.GetFiles( tests, "*.cs", SearchOption.AllDirectories )
			.Where( x => !x.Contains( $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}" ) && !x.Contains( $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}" ) )
			.Select( x => (Path: x, Text: File.ReadAllText( x )) )
			.ToList();

		// A fake can be defined in one file and assigned in another, by a qualified name (Fakes.Init)
		var unmanaged = files.SelectMany( x => UnmanagedMethod().Matches( x.Text ) ).Select( m => m.Groups["name"].Value ).ToHashSet( StringComparer.Ordinal );

		var problems = new List<string>();
		foreach ( var (path, text) in files )
		{
			if ( !text.Contains( "__N." ) ) continue;

			foreach ( Match m in FakeAssignment().Matches( text ) )
			{
				if ( !managedFields.Contains( m.Groups["field"].Value ) ) continue;

				var rhs = m.Groups["rhs"].Value;
				var target = TargetMethod().Match( rhs );
				var method = target.Success ? target.Groups["name"].Value.Split( '.' )[^1] : null;
				if ( rhs.Contains( "unmanaged" ) || (method != null && unmanaged.Contains( method )) )
				{
					int line = 1 + text.AsSpan( 0, m.Index ).Count( '\n' );
					problems.Add( $"{Path.GetRelativePath( root, path )}:{line}: {m.Groups["field"].Value}" );
				}
			}
		}

		if ( problems.Count == 0 ) return ExitCode.Success;

		Log.Error( "These tests fake a native function with an unmanaged function, but the managed backend's tables hold managed function pointers:" );
		foreach ( var problem in problems ) Log.Error( $"  {problem}" );
		Log.Error( "Translate each fake: drop [UnmanagedCallersOnly] and any `(delegate* unmanaged<...>)` casts, and give the method the wrapper's natural types: bool for int returns, string for IntPtr strings, the enum for long, `out T`/`ref T` for pointers, the struct by value for struct pointers. The field's type in Sandbox.Engine/Interop.Engine.cs is the signature to match." );
		return ExitCode.Failure;
	}

	[GeneratedRegex( @"internal static delegate\*<[^;]*>\s+(?<field>\w+);" )]
	private static partial Regex ManagedField();

	[GeneratedRegex( @"\[UnmanagedCallersOnly[^\]]*\]\s*(?:\[[^\]]*\]\s*)*(?:static\s+|private\s+|internal\s+|public\s+|unsafe\s+)*[\w<>\[\]\*\s]+?\s(?<name>\w+)\s*\(" )]
	private static partial Regex UnmanagedMethod();

	[GeneratedRegex( @"__N\.(?<field>\w+)\s*=\s*(?<rhs>[^;]+);" )]
	private static partial Regex FakeAssignment();

	[GeneratedRegex( @"&\s*(?<name>[\w.]+)\s*$" )]
	private static partial Regex TargetMethod();
}

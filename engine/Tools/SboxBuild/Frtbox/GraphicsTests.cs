using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Facepunch.Frtbox;

// Found in the source rather than listed, so a drawing test upstream adds joins the GPU shard.
internal static class GraphicsTests
{
	static readonly Regex AsksForADevice = new( @"TestGraphics\.Require\b|Missing\.Gpu\s*\(|""SBOX_TEST_GRAPHICS""" );
	static readonly Regex Namespace = new( @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline );
	static readonly Regex TestClass = new( @"\[TestClass\b[^\]]*\](?:\s*\[[^\]]*\])*\s*(?:(?:public|internal|sealed|partial|static|abstract)\s+)*class\s+(\w+)" );

	public static IReadOnlyList<string> Classes( string testsDir )
	{
		var classes = new SortedSet<string>( StringComparer.Ordinal );
		foreach ( var file in Directory.EnumerateFiles( testsDir, "*.cs", SearchOption.AllDirectories ) )
		{
			var relative = Path.GetRelativePath( testsDir, file ).Replace( '\\', '/' );
			if ( relative.StartsWith( "bin/" ) || relative.StartsWith( "obj/" ) ) continue;

			var text = File.ReadAllText( file );
			if ( !AsksForADevice.IsMatch( text ) ) continue;

			var ns = Namespace.Match( text ) is { Success: true } m ? m.Groups[1].Value + "." : "";
			foreach ( Match type in TestClass.Matches( text ) ) classes.Add( ns + type.Groups[1].Value );
		}

		return classes.ToList();
	}

	public static string Filter( IEnumerable<string> classes ) => string.Join( "|", classes.Select( x => $"FullyQualifiedName~{x}." ) );

	public static string Excluding( IEnumerable<string> classes ) => string.Join( "&", classes.Select( x => $"FullyQualifiedName!~{x}." ) );
}

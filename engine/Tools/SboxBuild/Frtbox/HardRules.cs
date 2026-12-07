using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Facepunch.Frtbox;

// Self-contained (with engine/Tests/Shared/HardRuleSkip.cs): Sandbox.Test.Unit compiles it in.
internal static class HardRules
{
	public const string Category = "HardRule";

	public sealed record Machine( bool Windows, bool SteamShaderCache )
	{
		public static Machine This()
		{
			var programs = Environment.GetEnvironmentVariable( "ProgramFiles(x86)" );
			var cache = string.IsNullOrEmpty( programs ) ? null : Path.Combine( programs, "Steam", "steamapps", "shadercache" );
			return new( OperatingSystem.IsWindows(), cache is not null && Directory.Exists( cache ) );
		}
	}

	public static bool Holds( string message, Machine machine )
	{
		var text = (message ?? "").Trim();
		if ( text.StartsWith( HardRuleSkip.NotWindows, StringComparison.Ordinal ) ) return !machine.Windows;
		if ( text.StartsWith( HardRuleSkip.NoSteamShaderCache, StringComparison.Ordinal ) ) return !machine.SteamShaderCache;
		return false;
	}

	public static List<(string Name, string Outcome, string Message)> NotRun( string trx )
	{
		var found = new List<(string, string, string)>();
		if ( !File.Exists( trx ) ) return found;

		var doc = XDocument.Load( trx );
		XNamespace ns = doc.Root.Name.Namespace;
		var hardRule = doc.Descendants( ns + "UnitTest" )
			.Where( x => x.Descendants( ns + "TestCategoryItem" ).Any( c => (string)c.Attribute( "TestCategory" ) == Category ) )
			.ToDictionary( x => (string)x.Attribute( "id" ), x => (string)x.Element( ns + "TestMethod" )?.Attribute( "className" ) );

		foreach ( var result in doc.Descendants( ns + "UnitTestResult" ) )
		{
			var outcome = (string)result.Attribute( "outcome" );
			if ( outcome is "Passed" or "Failed" or "Error" or "Timeout" or "Aborted" ) continue;
			if ( !hardRule.TryGetValue( (string)result.Attribute( "testId" ), out var className ) ) continue;
			var message = (string)result.Descendants( ns + "Message" ).FirstOrDefault()
				?? (string)result.Descendants( ns + "StdOut" ).FirstOrDefault() ?? "";
			found.Add( ($"{className}.{(string)result.Attribute( "testName" )}", outcome, message.Trim()) );
		}
		return found;
	}

	public static List<string> Problems( IEnumerable<(string Name, string Outcome, string Message)> notRun, Machine machine ) =>
		notRun.Where( x => !Holds( x.Message, machine ) )
			.Select( x => $"hard-rule test {x.Name} did not run ({x.Outcome}: {x.Message.Split( '\n' )[0].Trim()}); a hard rule passes only by running" )
			.ToList();
}

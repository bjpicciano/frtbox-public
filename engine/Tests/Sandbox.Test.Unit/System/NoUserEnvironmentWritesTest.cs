using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SystemTests;

// The one guard for the rule that our executables change nothing outside the install folder beyond the process (an installed s&box reads the same names); deliberate writes go through Frtbox.UserState
[TestClass, TestCategory( "HardRule" )]
public class NoUserEnvironmentWritesTest
{
	const string Registry = "writes the registry";

	static readonly (string What, Regex Pattern)[] Writes =
	[
		("sets a user- or machine-level environment variable", new( @"SetEnvironmentVariable\s*\([^;]*EnvironmentVariableTarget\s*\.\s*(User|Machine)", RegexOptions.Singleline )),
		(Registry, new( @"CreateSubKey\s*\(|DeleteSubKey(Tree)?\s*\(|DeleteValue\s*\(|OpenSubKey\s*\([^;)]*,\s*true\b", RegexOptions.Singleline )),
		("changes shell state", new( @"ICustomDestinationList|SHChangeNotify\s*\(|IShellLinkW" )),
		("uses a folder under the user profile", new( @"SpecialFolder\s*\.\s*(LocalApplicationData|ApplicationData|CommonApplicationData|UserProfile|Desktop|DesktopDirectory|MyDocuments|Personal|StartMenu|Programs|Startup|Favorites|Recent|SendTo|Templates|MyMusic|MyPictures|MyVideos)\b" )),
	];

	// %LOCALAPPDATA%\frtbox is ours: no installed s&box reads it
	static readonly Dictionary<string, (string Guard, string ReadsOnly)> Allowed = new( StringComparer.OrdinalIgnoreCase )
	{
		["engine/Launcher/Shared/EngineVariable.cs"] = ("UserState.Allows(", null),
		["engine/Sandbox.Engine/Frtbox/UserState.cs"] = ("Allows(", null),
		["engine/Sandbox.Tools/Frtbox/ShellIntegration.cs"] = ("UserState.Allows(", null),
		["engine/Sandbox.Tools/Utility/FileAssociations.cs"] = ("if ( !Frtbox.ShellIntegration.MayAssociate() ) return;", null),
		["engine/Sandbox.Tools/TaskbarJumpList.cs"] = ("!Frtbox.ShellIntegration.MayUpdateJumpList()", null),
		["engine/Launcher/SboxCli/Skills.cs"] = ("Frtbox.UserState.Allows(", null),
		["game/addons/tools/Code/CodeEditors/CodeEditorLocator.cs"] = (null, "expands ~ in a code editor's path"),
		["engine/Launcher/PanelGallery/Gallery/FolderSelectorPage.cs"] = (null, "a folder picker's starting folder"),
		["engine/Launcher/StandaloneTest/LauncherPreferences.cs"] = (null, "the default folder offered for new projects, written only when the user creates one there"),
	};

	[TestMethod]
	public void NothingOutsideTestsWritesUserStateUnguarded()
	{
		var dir = new DirectoryInfo( AppContext.BaseDirectory );
		while ( dir != null && !File.Exists( Path.Combine( dir.FullName, "engine", "manifest.def" ) ) ) dir = dir.Parent;
		if ( dir == null ) Assert.Inconclusive( "Not running from a checkout" );

		var sep = Path.DirectorySeparatorChar;
		var files = new[] { "engine", "game" }
			.Select( x => Path.Combine( dir.FullName, x ) )
			.Where( Directory.Exists )
			.SelectMany( x => Directory.EnumerateFiles( x, "*.cs", SearchOption.AllDirectories ) )
			.Where( x => !x.Contains( $"{sep}obj{sep}" ) && !x.Contains( $"{sep}bin{sep}" ) && !x.Contains( $"{sep}Tests{sep}" ) && !x.Contains( $"{sep}UnitTests{sep}" ) && !x.Contains( $"{sep}unittest{sep}" ) );

		var problems = new List<string>();
		var matched = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in files )
		{
			var text = File.ReadAllText( file );
			// A registry call only in code that names the registry: managed methods share names like DeleteValue
			var what = Writes.Where( x => x.Pattern.IsMatch( text ) && (x.What != Registry || text.Contains( "Registry", StringComparison.Ordinal )) ).Select( x => x.What ).ToList();
			if ( what.Count == 0 ) continue;

			var rel = Path.GetRelativePath( dir.FullName, file ).Replace( '\\', '/' );
			matched.Add( rel );
			if ( !Allowed.TryGetValue( rel, out var allowed ) )
				problems.Add( $"{rel} {string.Join( " and ", what )} outside Frtbox.UserState" );
			else if ( allowed.Guard is not null && !text.Contains( allowed.Guard, StringComparison.Ordinal ) )
				problems.Add( $"{rel} {string.Join( " and ", what )} without its guard {allowed.Guard}" );
		}

		problems.AddRange( Allowed.Keys.Where( x => !matched.Contains( x ) ).Select( x => $"{x} is allowed here but matches nothing: remove it from the list" ) );
		Assert.AreEqual( 0, problems.Count, string.Join( "\n", problems ) );
	}

	// A process inherits s&box's FACEPUNCH_ENGINE from the user level, so nothing outside tests reads it, and nothing persists it
	[TestMethod]
	public void NothingOutsideTestsReadsOrPersistsTheUpstreamEngineVariable()
	{
		var dir = new DirectoryInfo( AppContext.BaseDirectory );
		while ( dir != null && !File.Exists( Path.Combine( dir.FullName, "engine", "manifest.def" ) ) ) dir = dir.Parent;
		if ( dir == null ) Assert.Inconclusive( "Not running from a checkout" );

		var name = new Regex( @"""FACEPUNCH_ENGINE""|\bUpstreamVariable\b" );
		var read = new Regex( @"GetEnvironmentVariable\s*\(\s*(""FACEPUNCH_ENGINE""|([\w.]*\.)?UpstreamVariable)" );
		var persisted = new Regex( @"SetEnvironmentVariable\s*\([^;]*EnvironmentVariableTarget\s*\.\s*(User|Machine)|Registry\.", RegexOptions.Singleline );

		var sep = Path.DirectorySeparatorChar;
		var problems = new List<string>();
		foreach ( var file in new[] { "engine", "game" }.Select( x => Path.Combine( dir.FullName, x ) ).Where( Directory.Exists )
			.SelectMany( x => Directory.EnumerateFiles( x, "*.cs", SearchOption.AllDirectories ) )
			.Where( x => !x.Contains( $"{sep}obj{sep}" ) && !x.Contains( $"{sep}bin{sep}" ) && !x.Contains( $"{sep}Tests{sep}" ) && !x.Contains( $"{sep}UnitTests{sep}" ) && !x.Contains( $"{sep}unittest{sep}" ) ) )
		{
			// Code only: comments may name it
			var code = string.Join( "\n", File.ReadAllLines( file ).Where( x => !x.TrimStart().StartsWith( "//", StringComparison.Ordinal ) ) );
			if ( !name.IsMatch( code ) ) continue;

			var rel = Path.GetRelativePath( dir.FullName, file ).Replace( '\\', '/' );
			if ( read.IsMatch( code ) ) problems.Add( $"{rel} reads FACEPUNCH_ENGINE" );
			if ( persisted.IsMatch( code ) ) problems.Add( $"{rel} names FACEPUNCH_ENGINE beside a user-level, machine-level or registry access" );
		}

		Assert.AreEqual( 0, problems.Count, string.Join( "\n", problems ) );
	}
}

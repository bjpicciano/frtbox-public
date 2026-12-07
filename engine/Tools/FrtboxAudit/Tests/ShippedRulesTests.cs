using Frtbox.Audit;

namespace Frtbox.Audit.Tests;

[TestClass]
public class ShippedRulesTests
{
	static readonly RuleSet Shipped = RuleSet.Load( FindRules() );

	static string FindRules()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			var candidate = Path.Combine( dir.FullName, "engine", "Tools", "FrtboxAudit", "rules.json" );
			if ( File.Exists( candidate ) ) return candidate;
		}
		throw new FileNotFoundException( "rules.json not found above the test assembly" );
	}

	static List<Finding> Audit( MemoryRepo repo, string rule ) => new RepoAuditor( Shipped, repo, r => r.Id == rule ).Run().Where( f => f.RuleId == rule ).ToList();

	[TestMethod]
	public void EveryRuleIsReportedByItsMode()
	{
		var repo = Report.RulesFor( Shipped, "repo" ).Select( r => r.Id ).ToList();
		var build = Report.RulesFor( Shipped, "build" ).Select( r => r.Id ).ToList();
		Assert.IsTrue( repo.All( id => !id.StartsWith( "build." ) ) );
		Assert.IsTrue( build.All( id => id.StartsWith( "build." ) ) );
		Assert.AreEqual( Shipped.Rules.Count, repo.Count + build.Count );
	}

	[TestMethod]
	public void ValveHeaderIsFlaggedButLicenseTextsAreNot()
	{
		var repo = new MemoryRepo()
			.Add( "game/core/shaders/common.fxc", "// Copyright (c) Valve Corporation, All rights reserved. ====\n#include \"x\"" )
			.Add( "game/thirdpartylegalnotices/licenses/directx-shader-compiler", "Copyright 2013-2014 RAD Game Tools and Valve Software" )
			.Add( "engine/Foo.cs", "// Assets by Valve Corporation\nclass Foo {}" );
		var f = Audit( repo, "copyright.valve" );
		Assert.AreEqual( 1, f.Count );
		Assert.AreEqual( "game/core/shaders/common.fxc", f[0].Path );
	}

	[TestMethod]
	public void ServiceHostIgnoresCommentsAndDocsAndSplitsDocLinks()
	{
		var repo = new MemoryRepo()
			.Add( "engine/A.cs", """
				/// See <a href="https://sbox.game/dev/doc/x">docs</a>
				// played from https://sbox.game/
				var url = $"https://sbox.game/{org}/{ident}";
				[HelpUrl( "https://sbox.game/dev/doc/scene/" )]
				var cdn = "https://cdn.sbox.game/a.png";
				var ok = "Sandbox.Game";
				help.AddOption( "Developer Documentation", "article", () => EditorUtility.OpenFolder( "https://sbox.game/dev/" ) );
				var developer = "https://sbox.game/developers/keys";
				var stats = await Http.GetAsync( "https://sbox.game/dev/api/stats" );
				""" )
			.Add( "README.md", "Upstream lives at https://sbox.game" )
			.Add( "engine/Tests/Sandbox.Test.Unit/System/BBCodeParserTest.cs", "var html = BBCodeParser.ToHtml( \"[url]https://sbox.game/[/url]\" );" )
			.Add( "game/unittest/styles/valid.simple.scss", "a { background-image: url( https://files.facepunch.com/a.png ); }" );
		var hosts = Audit( repo, "service.host" );
		CollectionAssert.AreEqual( new[] { "engine/A.cs:3", "engine/A.cs:5", "engine/A.cs:8", "engine/A.cs:9" }, hosts.Select( x => $"{x.Path}:{x.Line}" ).ToArray() );
		var docs = Audit( repo, "service.doc-link" );
		CollectionAssert.AreEqual( new[] { 4, 7 }, docs.Select( x => x.Line ).ToArray() );
		Assert.IsTrue( docs.All( x => x.Severity == Severity.Error ), "a documentation link fails the audit: the editor's Help menu has the one there is" );
	}

	[TestMethod]
	public void SecretsAreRedacted()
	{
		var dsn = "https://0123456789abcdef0123456789abcdef@o1.ingest.sentry.io/42";
		var repo = new MemoryRepo().Add( "engine/E.cs", $"static string Dsn => \"{dsn}\";" );
		var f = Audit( repo, "service.secret" ).Single();
		Assert.IsFalse( f.Message.Contains( dsn ) || f.Evidence!.Contains( dsn ) );
	}

	[TestMethod]
	public void BrandingSkipsIdentifiersTestsAndLicense()
	{
		var repo = new MemoryRepo()
			.Add( "engine/Sandbox.Tools/About.cs", """
				using Facepunch.ActionGraphs;
				namespace Sandbox.Tools;
				class About { string a = "About s&box editor"; string b = "https://github.com/Facepunch/sbox-public"; string c = "© Facepunch Studios"; }
				// s&box in a comment
				""" )
			.Add( "engine/Tests/Sandbox.Test.Unit/T.cs", "var s = \"s&box\";" )
			.Add( "LICENSE.md", "Copyright (c) 2025 Facepunch Studios Ltd" )
			.Add( "game/addons/menu/Localization/en/menu.json", "{ \"menu.about\": \"About s&box\" }" )
			.Add( "game/addons/menu/Code/A.razor", "<label>Verified by Facepunch</label>" );
		var f = Audit( repo, "branding.text" );
		CollectionAssert.AreEqual(
			new[] { "engine/Sandbox.Tools/About.cs:3 s&box", "game/addons/menu/Code/A.razor:1 Facepunch", "game/addons/menu/Localization/en/menu.json:1 s&box" },
			f.Select( x => $"{x.Path}:{x.Line} {x.Message.Replace( "branding ", "" )}" ).ToArray() );
	}

	[TestMethod]
	public void SkipKeysNameOnlyAttribution()
	{
		var e = Assert.ThrowsException<InvalidDataException>( () => RuleSet.Parse( """
			{ "rules": [ { "id": "t", "kind": "content", "explanation": "x", "regex": [ "x" ], "scopes": [ { "include": [ "*.json" ], "skipKeys": [ "Author", "Comment" ] } ] } ] }
			""" ) );
		StringAssert.Contains( e.Message, "'Comment'" );
	}

	[TestMethod]
	public void LegalAttributionIsNotBranding()
	{
		var repo = new MemoryRepo()
			.Add( "game/thirdpartylegalnotices/asset_provenance.json", """
				{ "Assets": [ { "Path": "a/b/c/tone.flac", "Origin": "s&box test fixture", "Author": "Facepunch Studios Ltd (Lorenz Junglas)", "License": "MIT" } ] }
				""" )
			.Add( "game/thirdpartylegalnotices/dependency_index.json", """
				{ "Statement": "Used by s&box.", "Components": [ { "Name": "X", "Copyright": [ "2020 Someone", "2024 Facepunch Studios" ] } ] }
				""" )
			.Add( "game/addons/x/.sbproj", """{ "Author": "Facepunch" }""" );
		var f = Audit( repo, "branding.text" );
		CollectionAssert.AreEqual(
			new[] { "game/addons/x/.sbproj Facepunch", "game/thirdpartylegalnotices/asset_provenance.json s&box", "game/thirdpartylegalnotices/dependency_index.json s&box" },
			f.Select( x => $"{x.Path} {x.Message.Replace( "branding ", "" )}" ).ToArray() );
	}

	[TestMethod]
	public void BrandingAllowsUpstreamLabelsAndTheCredit()
	{
		string[] allowed =
		[
			"Documentation (upstream s&box)",
			"Documentation (upstream s&&box)",
			"f&rtbox editor, based on s&box by Facepunch Studios Ltd (MIT License)",
			"Based on s&&box by Facepunch",
			"s&box.slnx",
		];
		string[] flagged =
		[
			"s&box documentation",
			"s&box documentation (upstream)",
			"s&box docs (upstream)",
			"s&&box documentation (upstream)",
			"Documentation (upstream s&box) here",
			"Open the Documentation (upstream s&box)",
			"s&",
			"S&&",
			"Welcome to s&box (upstream)",
			"s&box Editor (upstream)",
			"Open s&box now (upstream)",
			"Welcome to s&box for free (upstream)",
			"Powered by s&box - free (upstream)",
			"S&BOX EDITOR (UPSTREAM)",
			"s&box DOCUMENTATION (UPSTREAM)",
			"the s&box documentation for every engine feature (upstream)",
			"s&box (upstream) by Facepunch",
			"built on s&box by Facepunch",
			"based on s&box",
			"About s&&box editor",
			"Made by Facepunch",
			"Open s&box.slnxt",
			"Open s&box.slnx",
			"s&box.slnx editor",
			"s&box docs (upstream) Editor",
			"s&box forums (upstream)	Now",
			"About s&#38;box",
			"About s&#x26;box",
			"based on s&#38;box",
			"Welcome to s&box docs (upstream)",
			"Open the s&box documentation (upstream)",
			"s&box docs (upstream).",
		];
		var lines = allowed.Concat( flagged ).Select( ( text, i ) => $"string s{i} = \"{text}\";" );
		var repo = new MemoryRepo()
			.Add( "engine/Sandbox.Tools/Links.cs", string.Join( "\n", lines ) )
			.Add( "game/addons/tools/About.razor", "<label>Based on s&amp;box by Facepunch</label>\n<label>Documentation (upstream s&amp;&amp;box)</label>\n<label>About s&amp;&amp;box</label>\n<label>Based on s&#38;box by Facepunch</label>\n<label>s&amp;</label>" )
			// Test code is skipped folder by folder; shipped folders with test-like names are not
			.Add( "engine/Launcher/PanelGallery/UiTests/Page.razor", "<label>s&box</label>" )
			.Add( "game/addons/tools/Code/WidgetGallery/Examples/Scene/Tests/A.cs", "string s = \"s&box\";" )
			.Add( "engine/Sandbox.Compiling.Test/A.cs", "string s = \"s&box\";" )
			.Add( "game/unittest/A.cs", "string s = \"s&box\";" )
			.Add( "game/editor/MovieMaker/UnitTests/A.cs", "string s = \"s&box\";" );
		var f = Audit( repo, "branding.text" );
		var expected = new[] { "engine/Launcher/PanelGallery/UiTests/Page.razor:1" }
			.Concat( flagged.Select( ( _, i ) => $"engine/Sandbox.Tools/Links.cs:{allowed.Length + i + 1}" ) )
			.Append( "game/addons/tools/About.razor:3" )
			.Append( "game/addons/tools/About.razor:5" )
			.Append( "game/addons/tools/Code/WidgetGallery/Examples/Scene/Tests/A.cs:1" );
		CollectionAssert.AreEqual( expected.ToArray(), f.Select( x => $"{x.Path}:{x.Line}" ).ToArray() );
	}

	[TestMethod]
	public void PlatformUiInEditorCode()
	{
		var repo = new MemoryRepo()
			.Add( "game/addons/tools/Code/Editor/Pages.cs", """
				[Title( "Publishing" ), Icon( "cloud_upload" )]
				class A { }
				[Title( "Organization Ident" )] public string Org { get; set; }
				menu.AddOption( "Upload to Workshop", "upload", Upload );
				Step( "Refreshing cloud assets" );
				button.ToolTip = $"Sign in to {Global.BackendTitle}";
				Title = $"{title} - f&rtbox editor - offline";
				menu.AddOption( "Export..", "save_alt", Export );
				// menu.AddOption( "Publish", "publish", Publish );
				var url = PublishUrl( "Publish" );
				Log.Info( "Uploading textures" );
				""" )
			.Add( "engine/Sandbox.Engine/Achievements.cs", "[Title( \"Get Achievement\" )] public static void Unlock() { }" )
			.Add( "game/editor/MovieMaker/UnitTests/A.cs", "menu.AddOption( \"Publish\" );" );
		var f = Audit( repo, "platform.editor-ui" );
		CollectionAssert.AreEqual( new[] { 1, 4, 5, 6, 7 }, f.Select( x => x.Line ).ToArray(), string.Join( "\n", f.Select( x => $"{x.Path}:{x.Line} {x.Message}" ) ) );
		Assert.IsTrue( f.All( x => x.Path == "game/addons/tools/Code/Editor/Pages.cs" ) );
	}

	[TestMethod]
	public void PlatformUiInConstantsAndRawStrings()
	{
		var repo = new MemoryRepo()
			.Add( "engine/Sandbox.Tools/Widgets.cs", """"
				const string DependencyTooltip = "Sort by unique assets, including dependencies already published.";
				public override string CopyAgentPrompt => $"Review the rules before you publish {name}";
				EditorUtility.Clipboard.Copy( $"""
					Check what an export ships.
					Read the publishing settings first.
					""" );
				const string ExportTooltip = "Choose what an export ships.";
				var url = "https://example.com/publish";
				const string HelpText = """
					Nothing here.
					""";
				"""" );
		var f = Audit( repo, "platform.editor-ui" );
		CollectionAssert.AreEqual( new[] { 1, 2, 3 }, f.Select( x => x.Line ).ToArray(), string.Join( "\n", f.Select( x => $"{x.Path}:{x.Line} {x.Message}" ) ) );
	}

	[TestMethod]
	public void PropertySummariesAreReadAsShownText()
	{
		var repo = new MemoryRepo()
			.Add( "game/addons/tools/Code/Editor/ProjectSettings/GameCategory.cs", """
				/// <summary>
				/// The game's own main menu, for the s&amp;box platform menu.
				/// </summary>
				[ResourceType( "scene" )]
				public string MenuScene { get; set; }

				/// <summary> Shown before the game is published. </summary>
				public bool Splash { get; set; }

				/// <summary> Upload the buffer to the GPU. </summary>
				public void UploadBuffer() { }

				/// <summary> The scene the game starts in. </summary>
				public string StartupScene { get; set; }
				// published in a comment, not a summary
				public int Count { get; set; }
				""" )
			.Add( "engine/Sandbox.Engine/Scene/A.cs", "/// <summary> As s&amp;box does. </summary>\npublic int X { get; set; }" );
		var f = Audit( repo, "platform.property-summary" );
		CollectionAssert.AreEqual( new[] { 2, 7 }, f.Select( x => x.Line ).ToArray(), string.Join( "\n", f.Select( x => $"{x.Path}:{x.Line} {x.Message}" ) ) );
		Assert.IsTrue( f.All( x => x.Path.StartsWith( "game/addons/tools/" ) ) );
	}

	[TestMethod]
	public void BrandingProjectKeepsSandboxNames()
	{
		var repo = new MemoryRepo()
			.Add( "engine/Launcher/Sbox/Sbox.csproj", "<Project><PropertyGroup>\n<AssemblyName>sbox</AssemblyName>\n<ApplicationIcon>sbox.ico</ApplicationIcon>\n</PropertyGroup></Project>" )
			.Add( "engine/Sandbox.Engine/Sandbox.Engine.csproj", "<Project><PropertyGroup><AssemblyName>Sandbox.Engine</AssemblyName><RootNamespace>Facepunch</RootNamespace></PropertyGroup></Project>" );
		var f = Audit( repo, "branding.project" );
		Assert.AreEqual( 2, f.Count );
		Assert.IsTrue( f.All( x => x.Path == "engine/Launcher/Sbox/Sbox.csproj" ) );
	}

	[TestMethod]
	public void FacepunchArtPathsReferencesAndPackages()
	{
		var repo = new MemoryRepo()
			.Add( "game/addons/citizen/Assets/models/citizen/citizen.vmdl", "{}" )
			.Add( "game/addons/sandbox/Assets/prefabs/npc.prefab", "{ \"Model\": \"models/citizen/citizen.vmdl\", \"Clothing\": \"models/citizen_clothes/hat/cap.clothing\" }" )
			.Add( "game/addons/menu/Localization/en/menu.json", "{ \"menu.avatar.clothing\": \"Clothing\" }" )
			.Add( "engine/Game.cs", "const string Ident = \"facepunch.sandbox\";\nusing Facepunch.ActionGraphs;\nvar u = \"https://facepunch.com\";" );

		Assert.AreEqual( "game/addons/citizen/Assets/models/citizen/citizen.vmdl", Audit( repo, "art.facepunch-path" ).Single().Path );
		Assert.AreEqual( "game/addons/sandbox/Assets/prefabs/npc.prefab", Audit( repo, "art.facepunch-reference" ).Single().Path );
		var pkg = Audit( repo, "art.facepunch-package" ).Single();
		Assert.AreEqual( "engine/Game.cs:1", $"{pkg.Path}:{pkg.Line}" );
	}

	[TestMethod]
	public void CompiledReadersAreFoundByTheirNames()
	{
		var repo = new MemoryRepo()
			.Add( "engine/Content/Files.cs", "var data = files.TryReadPrefixPooled( path, most, ref found );\n// TryReadPrefix, in a comment\nvar there = File.Exists( path );" )
			.Add( "engine/Content/Expression.cs", "internal sealed class ShaderExpressionContext { }" )
			.Add( "engine/Content/Source.cs", "var model = source.LoadModel( path );" );
		var found = Audit( repo, "source2.compiled-reader" ).Select( x => $"{x.Path}:{x.Line}" ).Order().ToArray();
		CollectionAssert.AreEqual( new[] { "engine/Content/Expression.cs:1", "engine/Content/Files.cs:1" }, found );
	}

	[TestMethod]
	public void PackageIdentsCountOnlyAsLiveConfiguration()
	{
		var repo = new MemoryRepo()
			.Add( "engine/Sandbox.Engine/Properties/launchSettings.json", "{ \"commandLineArgs\": \"-noasserts +game facepunch.sandbox facepunch.flatgrass\" }" )
			.Add( "engine/Sandbox.Engine/Avatar.cs", """
				// Loads facepunch.avatar from the backend
				await Backend.Storage.Set( (long)Utility.Steam.SteamId, "facepunch.avatar", "avatars", $"{slot}", json );
				return Backend.Storage.Delete( id, "facepunch.avatar", "avatar" );
				await Package.FetchAsync( "facepunch.avatar", false );
				var saved = Sandbox.Storage.Get( id, "facepunch.sandbox" );
				""" )
			.Add( "engine/Tests/Sandbox.Test.Unit/Services/OfflineBackendTest.cs", "Assert.IsNull( await Package.FetchAsync( \"facepunch.flatgrass\", false ) );" )
			.Add( "engine/Sandbox.Compiling.Test/Data/code/A.cs", "var s = \"facepunch.test\";" )
			.Add( "game/unittest/addons/dmmod/.sbproj", "{ \"PackageReferences\": [ \"facepunch.dm98\" ] }" )
			.Add( "game/editor/MovieMaker/UnitTests/Blocks.cs", "var s = \"facepunch.test\";" );
		var f = Audit( repo, "art.facepunch-package" );
		CollectionAssert.AreEqual(
			new[] { "engine/Sandbox.Engine/Avatar.cs:4 facepunch.avatar", "engine/Sandbox.Engine/Avatar.cs:5 facepunch.sandbox", "engine/Sandbox.Engine/Properties/launchSettings.json:1 facepunch.sandbox" },
			f.Select( x => $"{x.Path}:{x.Line} {x.Message.Replace( "Facepunch cloud package ", "" )}" ).ToArray() );
	}

	[TestMethod]
	[DataRow( "engine/Launcher/PanelGallery/UiTests/Pages/Fetch.cs" )]
	[DataRow( "game/addons/tools/Code/WidgetGallery/Examples/Scene/Tests/Fetch.cs" )]
	[DataRow( "game/core/materials/skybox/tests/Fetch.cs" )]
	[DataRow( "engine/Sandbox.Engine.Tests/Fetch.cs" )]
	public void ShippedFoldersNamedLikeTestsAreStillRead( string path )
	{
		var repo = new MemoryRepo().Add( path, "var a = await Http.GetAsync( \"https://services.sbox.game/api/v1/packages\" );\nvar b = \"facepunch.sandbox\";" );
		Assert.AreEqual( 1, Audit( repo, "service.host" ).Count, "service.host" );
		Assert.AreEqual( 1, Audit( repo, "art.facepunch-package" ).Count, "art.facepunch-package" );
	}

	const string RedirectTable = """
		{
			"Comment": "test table",
			"Redirects": [
				{ "Path": "models/citizen/citizen.vmdl", "To": "models/frtbox/mannequin/mannequin.vmdl", "Why": "x" },
				{ "Glob": "models/citizen_human/**/*.vmdl", "To": "models/frtbox/mannequin/mannequin.vmdl", "Why": "x" },
				{ "Glob": "models/citizen/**/*.vmat", "To": "materials/frtbox/mannequin/mannequin_body.vmat", "Why": "x" },
				{ "Prefix": "models/citizen_props/", "To": "models/frtbox/placeholder_prop.vmdl", "Why": "x" },
				{ "Glob": "weapons/**/*.vmdl", "To": "models/frtbox/placeholder_item.vmdl", "Why": "x" },
			],
		}
		""";

	static MemoryRepo RedirectedReferences() => new MemoryRepo()
		.Add( "engine/Game/Player.cs", """
			var a = Model.Load( "models/citizen/citizen.vmdl" );
			var b = Model.Load( "models/citizen_human/bodies/human_male.vmdl_c" );
			var c = Material.Load( "models/citizen/skin/citizen_skin_grey.vmat" );
			var d = $"models/citizen_props/{name}.vmdl";
			var e = Name.StartsWith( "models/citizen_human/" );
			var f = Model.Load( "weapons/m4a1/w_m4a1.vmdl" );
			var g = ResourceLibrary.Get<Clothing>( "models/citizen_clothes/hat/cap.clothing" );
			var h = Animation.Graph.Load( "models/citizen_human/animgraphs/human.ag" );
			var i = Material.Load( "models/citizen_human/skin.vmat" );
			var j = Name.StartsWith( "models/citizen_clothes/" );
			var k = $"models/citizen_human/sounds/{x}.sound";
			var l = $"models/citizen_props/{name}.vmdl_c";
			var m = "models/citizen_human/sounds/" + name + ".sound";
			var n = Model.Load( "models/citizen_props/" + name + ".vmdl" );
			""" );

	[TestMethod]
	public void RedirectedReferencesAreSatisfied()
	{
		var repo = RedirectedReferences().Add( "game/core/asset_redirects.json", RedirectTable );
		var f = Audit( repo, "art.facepunch-reference" );
		// Not served: a .clothing (JSON resources are never redirected), an animation graph, a material no rule's extension
		// matches, and a folder no rule serves paths in. The table is excluded by path.
		CollectionAssert.AreEqual(
			new[] { "7 models/citizen_clothes/hat/cap.clothing", "8 models/citizen_human/animgraphs/human.ag", "9 models/citizen_human/skin.vmat", "10 models/citizen_clothes/", "11 models/citizen_human/sounds/", "13 models/citizen_human/sounds/" },
			f.Select( x => $"{x.Line} {x.Message.Replace( "reference to Facepunch art: ", "" )}" ).ToArray() );
		Assert.IsTrue( f.All( x => x.Path == "engine/Game/Player.cs" ) );
	}

	[TestMethod]
	public void WithoutARedirectTableEveryReferenceCounts()
	{
		var f = Audit( RedirectedReferences(), "art.facepunch-reference" );
		Assert.AreEqual( 14, f.Count, string.Join( "\n", f.Select( x => $"{x.Path}:{x.Line} {x.Message}" ) ) );
	}

	[TestMethod]
	public void ABrokenRedirectTableCoversNothingAndIsReported()
	{
		var repo = RedirectedReferences().Add( "game/core/asset_redirects.json", """{ "Redirects": [ { "Path": "models/citizen/citizen.vmdl", "Glob": "models/**/*.vmdl", "To": "models/a.vmdl" } ] }""" );
		var f = Audit( repo, "art.facepunch-reference" );
		var table = f.Single( x => x.Path == "game/core/asset_redirects.json" );
		StringAssert.Contains( table.Message, "exactly one of Path, Prefix or Glob" );
		Assert.AreEqual( 14, f.Count( x => x.Path == "engine/Game/Player.cs" ) );
	}

	[TestMethod]
	[DataRow( "models/citizen/citizen.vmdl", true )]
	[DataRow( "/Models\\Citizen/Citizen.VMDL_c", true )]
	[DataRow( "models/citizen/citizen.vtex", false )]
	[DataRow( "models/citizen/skin/a/b.vmat", true )]
	[DataRow( "models/citizen", true )]
	[DataRow( "models/citizen_props/crate01/piece", true )]
	[DataRow( "models/citizen_human/", true )]
	[DataRow( "models", true )]
	[DataRow( "models/citizen_clothes", false )]
	[DataRow( "weapons/m4a1", true )]
	[DataRow( "materials", false )]
	[DataRow( "models/sbox/../citizen/./citizen.vmdl", true )]
	public void RedirectCoverage( string reference, bool covered ) => Assert.AreEqual( covered, AssetRedirects.Parse( RedirectTable ).Covers( reference ) );

	[TestMethod]
	[DataRow( "models/citizen_human/", "vmdl", true )]
	[DataRow( "models/citizen_human/", "VMDL_c", true )]
	[DataRow( "models/citizen_human/", "vmat", false )]
	[DataRow( "models/citizen_human/sounds", "sound", false )]
	[DataRow( "models/citizen", "vmat", true )]
	public void BuiltPathsInAFolderNeedARuleOfTheirType( string folder, string extension, bool covered ) =>
		Assert.AreEqual( covered, AssetRedirects.Parse( RedirectTable ).Covers( folder, extension ) );

	[TestMethod]
	public void ARedirectToAJsonResourceIsRejected()
	{
		var e = Assert.ThrowsException<InvalidDataException>( () => AssetRedirects.Parse( """{ "Redirects": [ { "Glob": "models/citizen_clothes/**/*.clothing", "To": "models/frtbox/none.clothing", "Why": "x" } ] }""" ) );
		StringAssert.Contains( e.Message, ".clothing" );
	}

	// The audit reads the table standalone, so its copy of the redirectable types must not drift from the engine reader.
	[TestMethod]
	public void RedirectableExtensionsMatchTheEngineReader()
	{
		var source = File.ReadAllText( Path.Combine( Path.GetDirectoryName( FindRules() )!, "..", "..", "Frtbox.Assets", "Redirects", "AssetRedirectTable.cs" ) );
		var set = System.Text.RegularExpressions.Regex.Match( source, @"RedirectableExtensions\s*\{[^}]*\}\s*=\s*new[^{]*\{(?<items>[^}]*)\}" );
		Assert.IsTrue( set.Success, "AssetRedirectTable.RedirectableExtensions not found" );
		var engine = System.Text.RegularExpressions.Regex.Matches( set.Groups["items"].Value, @"""(\w+)""" ).Select( x => x.Groups[1].Value ).Order().ToArray();
		CollectionAssert.AreEqual( engine, AssetRedirects.RedirectableExtensions.Order().ToArray() );
	}

	[TestMethod]
	public void NativeSdkRuleFlagsLinksNotInertBindings()
	{
		var repo = new MemoryRepo()
			.Add( "engine/Definitions/engine/ovrlipsync.def", "include \"../thirdparty/ovrlipsync/Include/OVRLipSync.h\"\nnative static class globalOVRLipSync as NativeEngine.OVRLipSyncGlobal\n{\n\tstatic ovrLipSyncResult ovrLipSync_Shutdown();\n}" )
			.Add( "engine/Sandbox.Engine/Audio/SoundHandle.LipSync.cs", "namespace OVRLipSync;\nclass A { void F() { OVRLipSyncGlobal.ovrLipSync_DestroyContext( 0 ); var d = \"aftermath_dumps\"; } }" )
			.Add( "engine/A/PInvoke.cs", "class P { [DllImport( \"OVRLipSync\" )] static extern int ovrLipSync_Initialize( int a, int b ); }" )
			.Add( "engine/A/Load.cs", "class L { void F() { NativeLibrary.Load( \"GFSDK_Aftermath_Lib.x64.dll\" ); } }" )
			.Add( "engine/A/Const.cs", "class C { const string Lib = \"ovrlipsync\"; [DllImport( Lib )] static extern void G(); }" )
			.Add( "engine/A/A.csproj", "<Project><ItemGroup><None Include=\"..\\thirdparty\\OVRLipSync.dll\" CopyToOutputDirectory=\"Always\" /></ItemGroup></Project>" )
			.Add( "engine/A/glue.cpp", "#include \"GFSDK_Aftermath.h\"\nint main() { return 0; }" );
		var f = Audit( repo, "dependency.native" );
		CollectionAssert.AreEqual(
			new[] { "engine/A/A.csproj:1", "engine/A/Const.cs:1", "engine/A/Load.cs:1", "engine/A/PInvoke.cs:1", "engine/A/glue.cpp:1" },
			f.Select( x => $"{x.Path}:{x.Line}" ).ToArray() );
	}

	[TestMethod]
	[DataRow( "A.cs", """[DllImport( "OVRLipSync" )] static extern int Init( int a, int b );""" )]
	[DataRow( "A.cs", """[DllImport( "GFSDK_Aftermath_Lib.x64" )] static extern int Enable( int flags );""" )]
	[DataRow( "A.cs", """[LibraryImport( "libOVRLipSync.so" )] private static partial int Init( int a, int b );""" )]
	[DataRow( "A.cs", """[LibraryImport( "GFSDK_Aftermath_Lib.x64.dll" )] private static partial int Enable( int flags );""" )]
	[DataRow( "A.cs", """const string Lib = "GFSDK_Aftermath_Lib.x64"; [DllImport( Lib )] static extern int Enable( int flags );""" )]
	[DataRow( "A.cs", """const string Lib = "libGFSDK_Aftermath_Lib.x64.so"; [LibraryImport( Lib )] private static partial int Enable( int flags );""" )]
	[DataRow( "A.cs", """const string Lib = "OVRLipSync"; [LibraryImport( Lib )] private static partial int Init( int a, int b );""" )]
	[DataRow( "A.cs", """[DllImport( Native.Name )] static extern int GFSDK_Aftermath_GetCrashDumpStatus( out int status );""" )]
	[DataRow( "A.cs", """[DllImport( Native.Name )] static extern int ovrLipSync_Initialize( int rate, int size );""" )]
	[DataRow( "A.cs", """var h = NativeLibrary.Load( "GFSDK_Aftermath_Lib.x64" );""" )]
	[DataRow( "A.cs", """var h = NativeLibrary.Load( "OVRLipSync.dll" );""" )]
	[DataRow( "A.cs", """var h = NativeLibrary.Load( Path.Combine( dir, "GFSDK_Aftermath_Lib.x64" ) );""" )]
	[DataRow( "A.cs", """NativeLibrary.TryLoad( Path.Combine( dir, "libOVRLipSync.so" ), out var h );""" )]
	[DataRow( "A.cs", """NativeLibrary.TryLoad( "libGFSDK_Aftermath_Lib.x64.so", out var h );""" )]
	[DataRow( "a.cpp", """void* h = dlopen( "libOVRLipSync.so", RTLD_NOW );""" )]
	[DataRow( "a.cpp", """extern "C" int GFSDK_Aftermath_EnableGpuCrashDumps( int version, int flags );""" )]
	public void NativeSdkLinkForms( string file, string code ) =>
		Assert.AreEqual( 1, Audit( new MemoryRepo().Add( "engine/A/" + file, code ), "dependency.native" ).Count, code );

	[TestMethod]
	public void CompiledAssetsAndArchives()
	{
		var repo = new MemoryRepo()
			.AddBinary( "game/core/models/a.vmdl_c" )
			.Add( "game/core/models/a.vmdl", "<!-- kv3 -->" )
			.AddBinary( "deps/pkg.zip" )
			.Add( "game/thirdpartylegalnotices/licenses/k4os.compression.lz4", "MIT" );
		Assert.AreEqual( "game/core/models/a.vmdl_c", Audit( repo, "binary.compiled-asset" ).Single().Path );
		Assert.AreEqual( "deps/pkg.zip", Audit( repo, "binary.archive" ).Single().Path );
	}
}

[TestClass]
public class BuildModeTests
{
	static readonly RuleSet Shipped = RuleSet.Load( Path.Combine( FindRoot(), "engine", "Tools", "FrtboxAudit", "rules.json" ) );

	static string FindRoot()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
			if ( File.Exists( Path.Combine( dir.FullName, "engine", "Tools", "FrtboxAudit", "rules.json" ) ) ) return dir.FullName;
		throw new DirectoryNotFoundException();
	}

	static readonly DependencyIndex Index = DependencyIndex.Parse( """
		{ "Components": [
			{ "Name": "Box3D", "License": "MIT" },
			{ "Name": "dotnet", "License": "MIT" },
			{ "Name": "Oculus LipSync", "License": "Oculus-SDK" }
		] }
		""" );

	[TestMethod]
	public void ClassifiesBinariesByName()
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-test-" ).FullName;
		try
		{
			// Empty placeholder files: build mode only looks at names, version resources and hashes.
			string[] files =
			[
				"bin/win64/engine2.dll", "bin/win64/tier0.dll", "bin/win64/OVRLipSync.dll", "bin/win64/GFSDK_Aftermath_Lib.x64.dll",
				"bin/win64/box3d.dll", "bin/win64/steam_api64.dll", "bin/win64/Qt6Core.dll", "bin/win64/mystery.dll",
				"bin/win64/spirv_optimizer.dll", "bin/win64/borealis_upscalers.dll", "bin/linuxsteamrt64/libspirv_optimizer.so",
				"bin/managed/Sandbox.Engine.dll", "bin/managed/System.Private.CoreLib.dll", "bin/managed/Facepunch.ActionGraphs.dll",
				"core/models/a.vmdl_c", "addons/citizen/models/citizen.vmdl", "core/readme.txt",
			];
			foreach ( var f in files )
			{
				var full = Path.Combine( dir, f );
				Directory.CreateDirectory( Path.GetDirectoryName( full )! );
				File.WriteAllBytes( full, [] );
			}

			var auditor = new BuildAuditor( Shipped, dir, Index, ["Sandbox.Engine"] );
			var found = auditor.Run().Select( x => $"{x.RuleId} {x.Path}" ).ToList();

			CollectionAssert.AreEquivalent( new[]
			{
				"build.denied-binary bin/managed/Facepunch.ActionGraphs.dll",
				"build.denied-binary bin/win64/GFSDK_Aftermath_Lib.x64.dll",
				"build.denied-binary bin/win64/OVRLipSync.dll",
				"build.denied-binary bin/win64/engine2.dll",
				"build.denied-binary bin/win64/tier0.dll",
				"build.denied-binary bin/win64/spirv_optimizer.dll",
				"build.denied-binary bin/win64/borealis_upscalers.dll",
				"build.denied-binary bin/linuxsteamrt64/libspirv_optimizer.so",
				"build.unlisted-binary bin/win64/mystery.dll",
				// The placeholder isn't the pinned Steamworks redistributable
				"build.hash-mismatch bin/win64/steam_api64.dll",
				"build.component-license bin/win64/Qt6Core.dll",
				"build.compiled-asset core/models/a.vmdl_c",
				"build.facepunch-art addons/citizen/models/citizen.vmdl",
			}, found, string.Join( "\n", found ) );
			Assert.AreEqual( files.Length, auditor.FilesChecked );
		}
		finally
		{
			Directory.Delete( dir, true );
		}
	}

	[TestMethod]
	public void StandInAndBreenOutputsPassTheBuildAudit()
	{
		var breen = BreenDll();
		if ( breen is null ) Assert.Inconclusive( "Facepunch.Breen is not in the NuGet package folder; restore the engine first" );

		var standIn = Path.Combine( AppContext.BaseDirectory, "Facepunch.ActionGraphs" );
		var impostor = typeof( BuildAuditor ).Assembly.Location;
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-test-" ).FullName;
		try
		{
			void Put( string from, string to )
			{
				var full = Path.Combine( dir, to );
				Directory.CreateDirectory( Path.GetDirectoryName( full )! );
				File.Copy( from, full );
			}
			Put( standIn + ".dll", "bin/managed/Facepunch.ActionGraphs.dll" );
			Put( standIn + ".pdb", "bin/managed/Facepunch.ActionGraphs.pdb" );
			Put( standIn + ".xml", "bin/managed/Facepunch.ActionGraphs.xml" );
			Put( breen, "bin/managed/Breen.dll" );
			Put( impostor, "bin/impostor/Facepunch.ActionGraphs.dll" );
			Put( standIn + ".pdb", "bin/impostor/Facepunch.ActionGraphs.pdb" );
			Put( standIn + ".dll", "bin/other/Facepunch.AssemblySchema.dll" );
			Put( impostor, "bin/other/Breen.dll" );

			var own = new Dictionary<string, string> { ["Frtbox.ActionGraphs"] = "Facepunch.ActionGraphs" };
			var index = DependencyIndex.Parse( """{ "Components": [ { "Name": "Facepunch.Breen", "License": "MIT" } ] }""" );
			var found = new BuildAuditor( Shipped, dir, index, ["Frtbox.ActionGraphs", "Facepunch.ActionGraphs"], ownAssemblies: own ).Run();
			CollectionAssert.AreEquivalent( new[]
			{
				"build.denied-binary bin/impostor/Facepunch.ActionGraphs.dll",
				"build.denied-binary bin/impostor/Facepunch.ActionGraphs.pdb",
				"build.denied-binary bin/other/Facepunch.AssemblySchema.dll",
				"build.unlisted-binary bin/other/Breen.dll",
			}, found.Select( x => $"{x.RuleId} {x.Path}" ).ToArray(), string.Join( "\n", found.Select( x => $"{x.RuleId} {x.Path} {x.Evidence}" ) ) );
		}
		finally
		{
			Directory.Delete( dir, true );
		}
	}

	static string? BreenDll()
	{
		var csproj = File.ReadAllText( Path.Combine( FindRoot(), "engine", "Sandbox.Engine", "Sandbox.Engine.csproj" ) );
		var version = System.Text.RegularExpressions.Regex.Match( csproj, @"Include=""Facepunch\.Breen""\s+Version=""([^""]+)""" ).Groups[1].Value;
		var packages = Environment.GetEnvironmentVariable( "NUGET_PACKAGES" ) ?? Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.UserProfile ), ".nuget", "packages" );
		var dll = Path.Combine( packages, "facepunch.breen", version.ToLowerInvariant(), "lib", "net10.0", "Breen.dll" );
		return version.Length > 0 && File.Exists( dll ) ? dll : null;
	}

	[TestMethod]
	[DataRow( """{ "project": "Frtbox.ActionGraphs", "company": "f&rtbox", "product": "^Frtbox\\.ActionGraphs$", "note": "n" }""" )]
	[DataRow( """{ "project": "Frtbox.ActionGraphs", "company": "^f&rtbox$", "product": "", "note": "n" }""" )]
	[DataRow( """{ "project": "Frtbox.ActionGraphs", "company": "^f&rtbox$", "product": "^Frtbox\\.ActionGraphs$" }""" )]
	[DataRow( """{ "company": "^f&rtbox$", "product": "^Frtbox\\.ActionGraphs$", "note": "n" }""" )]
	public void DenyExceptionsNameExactPairs( string exception ) =>
		Assert.ThrowsException<InvalidDataException>( () => RuleSet.Parse( $$"""{ "rules": [], "build": { "deny": [ { "reason": "x", "patterns": [ "a*" ], "except": [ {{exception}} ] } ] } }""" ) );

	[TestMethod]
	public void OwnProjectNamesComeFromProjectFiles()
	{
		var repo = new MemoryRepo()
			.Add( "engine/Launcher/Sbox/Sbox.csproj", "<Project><PropertyGroup><AssemblyName>frtbox</AssemblyName></PropertyGroup></Project>" )
			.Add( "engine/Sandbox.Engine/Sandbox.Engine.csproj", "<Project />" );
		// Assembly names only: the project file's own name (Sbox) isn't something the project builds
		CollectionAssert.AreEquivalent( new[] { "frtbox", "Sandbox.Engine" }, BuildAuditor.OwnProjectNames( repo ).ToArray() );
	}
}

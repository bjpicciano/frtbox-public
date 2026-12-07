using Frtbox.Audit;

namespace Frtbox.Audit.Tests;

[TestClass]
public class RuleKindTests
{
	const string Common = """
		"openLicenses": [ "MIT", "Apache-2.0" ],
		"steamworksComponents": [ "Steamworks SDK" ],
		"languages": { "csharp": [ ".cs" ], "xml": [ ".csproj", ".props" ], "doc": [ ".md", "" ], "cfamily": [ ".json" ] },
		""";

	static RuleSet Rules( string rules ) => RuleSet.Parse( "{" + Common + "\"rules\": [" + rules + "] }" );

	static List<Finding> Run( string rules, MemoryRepo repo ) => new RepoAuditor( Rules( rules ), repo ).Run();

	[TestMethod]
	public void ContentRuleCountsOnlyListedContexts()
	{
		var rule = """{ "id": "t.host", "kind": "content", "explanation": "x", "message": "host {match}", "regex": [ "example\\.com" ] }""";
		var repo = new MemoryRepo()
			.Add( "a.cs", "// see example.com\nvar u = \"https://example.com\";\nvar v = 1;" )
			.Add( "b.md", "example.com is documented here" );
		var f = Run( rule, repo );
		Assert.AreEqual( 1, f.Count );
		Assert.AreEqual( "a.cs", f[0].Path );
		Assert.AreEqual( 2, f[0].Line );
		Assert.AreEqual( "host example.com", f[0].Message );
	}

	[TestMethod]
	public void PerFileAggregatesAndRedacts()
	{
		var rule = """{ "id": "t.secret", "kind": "content", "explanation": "x", "perFile": true, "redact": true, "regex": [ "sig=[a-z0-9]{20,}" ], "scopes": [ { "contexts": [ "code", "string", "comment" ] } ] }""";
		var secret = "sig=abcdefghijklmnopqrstuvwxyz0123";
		var repo = new MemoryRepo().Add( "a.cs", $"var a = \"{secret}\";\n// {secret}\n" );
		var f = Run( rule, repo );
		Assert.AreEqual( 1, f.Count );
		StringAssert.Contains( f[0].Message, "+1 more lines" );
		Assert.IsFalse( f[0].Message.Contains( secret ) || f[0].Evidence!.Contains( secret ), "secret leaked into the report" );
	}

	[TestMethod]
	public void ScopesPickContextsPerFileType()
	{
		var rule = """
			{ "id": "t.brand", "kind": "content", "explanation": "x", "regex": [ "Brand" ],
			  "scopes": [ { "include": [ "*.cs" ], "contexts": [ "string" ] }, { "include": [ "*.json" ], "contexts": [ "code", "string" ] } ] }
			""";
		var repo = new MemoryRepo()
			.Add( "a.cs", "namespace Brand;\nvar t = \"Brand\";" )
			.Add( "b.json", "{ \"title\": \"Brand\" }" )
			.Add( "c.md", "Brand" );
		var f = Run( rule, repo );
		CollectionAssert.AreEqual( new[] { "a.cs:2", "b.json:1" }, f.Select( x => $"{x.Path}:{x.Line}" ).ToArray() );
	}

	[TestMethod]
	public void PathRuleOnlyBinary()
	{
		var rule = """{ "id": "t.exe", "kind": "path", "explanation": "x", "onlyBinary": true, "patterns": [ "*.dll" ] }""";
		var repo = new MemoryRepo().AddBinary( "bin/x.dll" ).Add( "docs/x.dll", "text pointer" );
		var f = Run( rule, repo );
		Assert.AreEqual( 1, f.Count );
		Assert.AreEqual( "bin/x.dll", f[0].Path );
	}

	const string ProvenanceRules = """
		{ "id": "t.exe", "kind": "path", "explanation": "x", "onlyBinary": true, "patterns": [ "*.dll" ] },
		{ "id": "t.prov", "kind": "provenance", "explanation": "x", "patterns": [ "*.png", "*.obj" ], "skipIfFlaggedBy": [ "t.exe" ] },
		{ "id": "t.manifest", "kind": "provenance-manifest", "explanation": "x" }
		""";

	[TestMethod]
	public void ProvenanceCoversArtAndBinaryData()
	{
		var manifest = """
			{ "Assets": [
				{ "Path": "game/art/ours/*.png", "Origin": "original work", "Author": "us", "License": "CC0-1.0" },
				{ "Path": "game/art/mit/*.png", "Origin": "x", "Author": "y", "License": "MIT" },
				{ "Path": "game/art/closed/*.png", "Origin": "x", "Author": "y", "License": "Proprietary" },
				{ "Path": "game/art/missing/*.png", "Origin": "x", "License": "MIT" },
				{ "Path": "game/art/gone/*.png", "Origin": "x", "Author": "y", "License": "MIT" }
			] }
			""";
		var repo = new MemoryRepo()
			.Add( "game/thirdpartylegalnotices/asset_provenance.json", manifest )
			.AddBinary( "game/art/ours/a.png" )        // CC0 is not on this test's open list: not covered
			.AddBinary( "game/art/mit/a.png" )         // covered
			.AddBinary( "game/art/closed/a.png" )      // entry has a closed license: not covered
			.AddBinary( "game/art/missing/a.png" )     // entry lacks Author: not covered
			.Add( "models/text.obj", "v 0 0 0" )  // text art still needs provenance
			.AddBinary( "data/scene.scene_d" )    // other binary data
			.AddBinary( "bin/x.dll" )             // owned by t.exe
			.Add( "src/a.cs", "class A {}" );
		var f = Run( ProvenanceRules, repo );

		CollectionAssert.AreEquivalent(
			new[] { "game/art/closed/a.png", "game/art/missing/a.png", "game/art/ours/a.png", "data/scene.scene_d", "models/text.obj" },
			f.Where( x => x.RuleId == "t.prov" ).Select( x => x.Path ).ToArray() );

		var manifestFindings = f.Where( x => x.RuleId == "t.manifest" ).ToList();
		Assert.AreEqual( 4, manifestFindings.Count, string.Join( "\n", manifestFindings ) );
		Assert.AreEqual( 1, manifestFindings.Count( x => x.Severity == Severity.Warning && x.Message.Contains( "art/gone" ) ) );
		Assert.IsTrue( manifestFindings.All( x => x.Line > 0 ) );
	}

	[TestMethod]
	public void DependencyIndexLicensesAndNotices()
	{
		var rules = """
			{ "id": "t.license", "kind": "index-license", "explanation": "x" },
			{ "id": "t.notice", "kind": "index-notice", "explanation": "x" }
			""";
		var index = """
			{ "Components": [
				{ "Name": "Open Thing", "License": "MIT" },
				{ "Name": "Closed Thing", "License": "Proprietary" },
				{ "Name": "Steamworks SDK", "License": "Valve" },
				{ "Name": "Renamed", "License": "Apache-2.0", "LicenseFile": "renamed-notice" }
			] }
			""";
		var repo = new MemoryRepo()
			.Add( "game/thirdpartylegalnotices/dependency_index.json", index )
			.Add( "game/thirdpartylegalnotices/licenses/open-thing", "MIT text" )
			.Add( "game/thirdpartylegalnotices/licenses/renamed-notice", "Apache text" );
		var f = Run( rules, repo );

		var license = f.Single( x => x.RuleId == "t.license" );
		StringAssert.Contains( license.Message, "Closed Thing" );
		Assert.AreEqual( 3, license.Line );
		var notice = f.Single( x => x.RuleId == "t.notice" );
		StringAssert.Contains( notice.Message, "licenses/closed-thing" );
	}

	[TestMethod]
	public void NugetVerdicts()
	{
		var rule = """
			{ "id": "t.nuget", "kind": "nuget", "explanation": "x",
			  "scopes": [ { "include": [ "*.csproj", "*.props" ], "contexts": [ "code" ] } ],
			  "packages": [
				{ "id": "Vendor.Closed", "verdict": "deny", "license": "none", "note": "closed" },
				{ "id": "Vendor.Binary", "verdict": "warn", "license": "MIT", "note": "binary only" },
				{ "id": "Vendor.Fine", "verdict": "allow" },
				{ "id": "Vendor.*", "verdict": "deny", "license": "unreviewed", "note": "review it" }
			  ] }
			""";
		var proj = """
			<Project>
				<ItemGroup>
					<PackageReference Include="Vendor.Closed" Version="1.2.3" />
					<PackageReference Include="Vendor.Binary" Version="2.0.0" />
					<PackageReference Include="Vendor.Fine" Version="1.0.0" />
					<PackageReference Include="Vendor.New" />
					<PackageReference Include="Other.Package" Version="1.0.0" />
					<!-- <PackageReference Include="Vendor.Closed" Version="0.1" /> -->
				</ItemGroup>
			</Project>
			""";
		var f = Run( rule, new MemoryRepo().Add( "a/a.csproj", proj ).Add( "Directory.Packages.props", "<Project><ItemGroup><PackageVersion Include=\"Vendor.Closed\" Version=\"1.2.3\" /></ItemGroup></Project>" ) );

		CollectionAssert.AreEqual(
			new[] { "Directory.Packages.props:1 Error", "a/a.csproj:3 Error", "a/a.csproj:4 Warning", "a/a.csproj:6 Error" },
			f.Select( x => $"{x.Path}:{x.Line} {x.Severity}" ).ToArray() );
		StringAssert.Contains( f[1].Message, "Vendor.Closed 1.2.3 (license: none): closed" );
	}

	[TestMethod]
	public void AnAllowVerdictWithVersionsAllowsOnlyThose()
	{
		var rule = """
			{ "id": "t.nuget", "kind": "nuget", "explanation": "x",
			  "scopes": [ { "include": [ "*.csproj" ], "contexts": [ "code" ] } ],
			  "packages": [ { "id": "Vendor.Pinned", "verdict": "allow", "license": "MIT", "versions": [ "1.0.0-rc.2" ] } ] }
			""";
		var proj = """
			<Project>
				<ItemGroup>
					<PackageReference Include="Vendor.Pinned" Version="1.0.0-RC.2" />
					<PackageReference Include="Vendor.Pinned" Version="1.0.0-rc.3" />
					<PackageReference Include="Vendor.Pinned" />
				</ItemGroup>
			</Project>
			""";
		var f = Run( rule, new MemoryRepo().Add( "a/a.csproj", proj ) );

		CollectionAssert.AreEqual( new[] { "a/a.csproj:4 Error", "a/a.csproj:5 Error" }, f.Select( x => $"{x.Path}:{x.Line} {x.Severity}" ).ToArray() );
		StringAssert.Contains( f[0].Message, "Vendor.Pinned 1.0.0-rc.3: its license was reviewed for 1.0.0-rc.2 only" );
		StringAssert.Contains( f[1].Message, "Vendor.Pinned with no version" );
	}

	[TestMethod]
	public void CopyrightReviewLedger()
	{
		var rules = """
			{ "id": "t.arr", "kind": "copyright-review", "explanation": "x", "message": "{match}{hint}", "regex": [ "all\\s+rights\\s+reserved" ], "headerLines": 5,
			  "skipLineIf": [ "^\\W*copyright ourcompany\\W+all rights reserved\\W*$" ],
			  "licenseHints": { "licensed under the apache license": "Apache-2.0" },
			  "reviewed": [
				{ "path": "src/apache.cs", "license": "Apache-2.0", "evidence": "Apache-2.0 notice, lines 1-2" },
				{ "path": "src/closed.cs", "license": "Proprietary", "evidence": "x" },
				{ "path": "**/wide.cs", "license": "MIT", "evidence": "x" },
				{ "path": "src/bare.cs", "license": "MIT", "evidence": "" },
				{ "path": "src/gone.cs", "license": "MIT", "evidence": "the header was removed since" }
			  ] },
			{ "id": "t.unused", "kind": "unused-pattern", "explanation": "x" }
			""";
		const string Arr = "// Copyright Vendor. All rights reserved.\n";
		var repo = new MemoryRepo()
			.Add( "src/apache.cs", "// Copyright Vendor. All Rights Reserved.\n// Licensed under the Apache License, Version 2.0\nclass A {}" )
			.Add( "src/closed.cs", Arr + "class B {}" )
			.Add( "src/wide.cs", Arr + "class C {}" )
			.Add( "src/bare.cs", Arr + "class D {}" )
			.Add( "src/unreviewed.cs", "// Copyright Vendor. All rights\n// reserved. Licensed under the Apache License, Version 2.0\nclass E {}" )
			.Add( "src/ours.cs", "// Copyright OurCompany. All rights reserved.\nclass F {}" )
			.Add( "src/gone.cs", "class G {}" )
			.Add( "src/deep.cs", "1\n2\n3\n4\n5\n6\n// All rights reserved" );

		var f = Run( rules, repo ).Select( x => $"{x.RuleId} {x.Severity} {x.Path}:{x.Line} {x.Message}" ).ToList();
		CollectionAssert.AreEquivalent( new[]
		{
			"t.arr Error src/bare.cs:1 \"All rights reserved\"",
			"t.arr Error src/closed.cs:1 \"All rights reserved\"",
			"t.arr Error src/wide.cs:1 \"All rights reserved\"",
			"t.arr Error src/unreviewed.cs:1 \"All rights reserved\" (the header mentions Apache-2.0; a hint, not a verdict)",
			"t.arr Error engine/Tools/FrtboxAudit/rules.json:8 reviewed entry 'src/closed.cs' has license 'Proprietary', which is not on openLicenses",
			"t.arr Error engine/Tools/FrtboxAudit/rules.json:9 reviewed entry '**/wide.cs' is too broad: give files by their path from the root, or a folder at least three literal levels deep",
			"t.arr Error engine/Tools/FrtboxAudit/rules.json:10 reviewed entry 'src/bare.cs' needs path, license and evidence",
			"t.unused Error engine/Tools/FrtboxAudit/rules.json:11 t.arr reviewed entry 'src/gone.cs' covers no file with a copyright trigger",
		}, f, string.Join( "\n", f ) );

		var parsed = Rules( rules );
		Assert.IsTrue( new RepoAuditor( parsed, repo, r => r.Id == "t.arr" ).Run().Any( x => x.RuleId == "t.unused" && x.Message.Contains( "src/gone.cs" ) ) );
		var unusedOnly = new RepoAuditor( parsed, repo, r => r.Id == "t.unused" ).Run();
		Assert.AreEqual( "t.arr reviewed entry 'src/gone.cs' covers no file with a copyright trigger", unusedOnly.Single().Message );
	}

	[TestMethod]
	public void RulesFileValidation()
	{
		Assert.ThrowsException<InvalidDataException>( () => Rules( """{ "id": "a", "kind": "content", "explanation": "x", "regex": [ "x" ] }, { "id": "a", "kind": "path", "explanation": "x" }""" ) );
		Assert.ThrowsException<InvalidDataException>( () => Rules( """{ "id": "a", "kind": "nope", "explanation": "x" }""" ) );
		Assert.ThrowsException<InvalidDataException>( () => Rules( """{ "id": "a", "kind": "path" }""" ) );
		Assert.ThrowsException<System.Text.Json.JsonException>( () => Rules( """{ "id": "a", "kind": "path", "explanation": "x", "patern": [ "*.dll" ] }""" ) );
	}
}

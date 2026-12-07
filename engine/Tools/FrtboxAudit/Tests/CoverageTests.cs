using System.Diagnostics;
using System.Text;
using Frtbox.Audit;

namespace Frtbox.Audit.Tests;

[TestClass]
public class CoverageTests
{
	static string RepoRoot()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
			if ( File.Exists( Path.Combine( dir.FullName, "engine", "Tools", "FrtboxAudit", "rules.json" ) ) ) return dir.FullName;
		throw new DirectoryNotFoundException();
	}

	static readonly RuleSet Shipped = RuleSet.Load( Path.Combine( RepoRoot(), "engine", "Tools", "FrtboxAudit", "rules.json" ) );

	static List<Finding> Audit( MemoryRepo repo, params string[] ids ) => new RepoAuditor( Shipped, repo, r => ids.Contains( r.Id ) ).Run().Where( f => ids.Contains( f.RuleId ) ).ToList();

	const string Common = """
		"openLicenses": [ "MIT" ],
		"languages": { "csharp": [ ".cs" ], "doc": [ ".md", "" ], "cfamily": [ ".json" ] },
		""";

	static RuleSet Rules( string rules, string extra = "" ) => RuleSet.Parse( "{" + Common + extra + "\"rules\": [" + rules + "] }" );


	// "MZ", e_lfanew at 0x3C pointing at "PE\0\0".
	internal static readonly byte[] Pe = MakePe();
	internal static readonly byte[] Elf = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0];
	internal static readonly byte[] MachO = [0xCF, 0xFA, 0xED, 0xFE, 7, 0, 0, 1];

	static byte[] MakePe()
	{
		var b = new byte[0x80];
		b[0] = (byte)'M'; b[1] = (byte)'Z';
		b[0x3C] = 0x40;
		"PE\0\0"u8.CopyTo( b.AsSpan( 0x40 ) );
		return b;
	}

	[TestMethod]
	public void MagicNumbers()
	{
		Assert.AreEqual( "PE", BuildAuditor.Format( Pe ) );
		Assert.AreEqual( "ELF", BuildAuditor.Format( Elf ) );
		Assert.AreEqual( "Mach-O", BuildAuditor.Format( MachO ) );
		Assert.AreEqual( "ar", BuildAuditor.Format( "!<arch>\n"u8 ) );
		Assert.AreEqual( "PDB", BuildAuditor.Format( "Microsoft C/C++ MSF 7.00\r\n\u001aDS\0\0\0"u8 ) );
		Assert.AreEqual( "wasm", BuildAuditor.Format( "\0asm\x01\0\0\0"u8 ) );
		Assert.AreEqual( "zip", BuildAuditor.Format( "PK\x03\x04"u8 ) );
		Assert.AreEqual( "7z", BuildAuditor.Format( [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C] ) );
		Assert.AreEqual( "gzip", BuildAuditor.Format( [0x1F, 0x8B, 8, 0] ) );
		Assert.IsNull( BuildAuditor.Format( "{ \"json\": 1 }"u8 ) );
		Assert.IsNull( BuildAuditor.Format( [] ) );
		Assert.IsNull( BuildAuditor.Format( "MZ is a postcode area in this long enough piece of plain text, which goes on for a while to pass 0x40 bytes."u8 ) );
	}

	[TestMethod]
	public void BuildFindsRenamedAndExtensionlessBinaries()
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-test-" ).FullName;
		try
		{
			var files = new Dictionary<string, byte[]>
			{
				["bin/linuxsteamrt64/engine2"] = Elf,
				["bin/linuxsteamrt64/sbox-server"] = Elf,
				["bin/linuxsteamrt64/mystery"] = Elf,
				["bin/win64/engine2.bin"] = Pe,
				["bin/win64/engine2.dll.bak"] = Pe,
				["bin/win64/payload.dat"] = Pe,
				["bin/win64/driver.sys"] = [],
				["bin/win64/control.ocx"] = [],
				["bin/osx/libthing.dylib.bak"] = MachO,
				["bin/managed/System.Evil.dll"] = Pe,
				["bin/win64/steamhelper_closed.dll"] = Pe,
				["bin/managed/System.Text.Json.dll"] = [],
				["core/notes.txt"] = "plain text, not a binary"u8.ToArray(),
			};
			foreach ( var (rel, bytes) in files )
			{
				var full = Path.Combine( dir, rel );
				Directory.CreateDirectory( Path.GetDirectoryName( full )! );
				File.WriteAllBytes( full, bytes );
			}

			var index = DependencyIndex.Parse( """{ "Components": [ { "Name": "dotnet", "License": "MIT" }, { "Name": "Box3D", "License": "MIT" } ] }""" );
			var found = new BuildAuditor( Shipped, dir, index, ["sbox-server"] ).Run().Select( x => $"{x.RuleId} {x.Path}" ).ToList();

			CollectionAssert.AreEquivalent( new[]
			{
				"build.denied-binary bin/linuxsteamrt64/engine2",
				"build.denied-binary bin/win64/engine2.bin",
				"build.denied-binary bin/win64/engine2.dll.bak",
				"build.unlisted-binary bin/linuxsteamrt64/mystery",
				"build.unlisted-binary bin/win64/payload.dat",
				"build.unlisted-binary bin/win64/driver.sys",
				"build.unlisted-binary bin/win64/control.ocx",
				"build.unlisted-binary bin/osx/libthing.dylib.bak",
				// A PE file needs a Microsoft version resource to pass as part of .NET; this one has none.
				"build.unlisted-binary bin/managed/System.Evil.dll",
				"build.unlisted-binary bin/win64/steamhelper_closed.dll",
			}, found, string.Join( "\n", found ) );
		}
		finally
		{
			Directory.Delete( dir, true );
		}
	}

	[TestMethod]
	public void AnExportCarriesTheNoticesOfExactlyWhatItShips()
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-test-" ).FullName;
		try
		{
			var files = new Dictionary<string, byte[]>
			{
				// SDL3 ships as an allowlisted binary, Inter as a font its Ships path names; Box3D doesn't ship
				["bin/win64/SDL3.dll"] = Pe,
				["core/fonts/Inter-Regular.ttf"] = "font"u8.ToArray(),
				["bin/thirdpartylegalnotices/LICENSE.md"] = "MIT"u8.ToArray(),
				["bin/thirdpartylegalnotices/licenses/inter/LICENSE"] = "OFL"u8.ToArray(),
				["bin/thirdpartylegalnotices/licenses/box3d"] = "MIT"u8.ToArray(),
			};
			foreach ( var (rel, bytes) in files )
			{
				var full = Path.Combine( dir, rel );
				Directory.CreateDirectory( Path.GetDirectoryName( full )! );
				File.WriteAllBytes( full, bytes );
			}

			var index = DependencyIndex.Parse( """
				{ "Components": [
					{ "Name": "SDL3", "License": "Zlib", "Ships": [ "bin/win64/SDL3.dll" ] },
					{ "Name": "Inter", "License": "OFL-1.1", "Ships": [ "core/fonts/Inter-*.ttf" ] },
					{ "Name": "Box3D", "License": "MIT", "Ships": [ "bin/win64/box3d.dll" ] }
				] }
				""" );
			var found = new BuildAuditor( Shipped, dir, index, [] ).Run().Where( x => x.RuleId.StartsWith( "build.notice" ) ).Select( x => $"{x.RuleId} {x.Path}" ).ToList();
			CollectionAssert.AreEquivalent( new[]
			{
				"build.notice-missing bin/thirdpartylegalnotices/licenses/sdl3",
				"build.notice-extra bin/thirdpartylegalnotices/licenses/box3d",
			}, found, string.Join( "\n", found ) );

			Directory.Delete( Path.Combine( dir, "bin", "thirdpartylegalnotices" ), true );
			Assert.IsFalse( new BuildAuditor( Shipped, dir, index, [] ).Run().Any( x => x.RuleId.StartsWith( "build.notice" ) ) );
		}
		finally
		{
			Directory.Delete( dir, true );
		}
	}

	[TestMethod]
	public void AnExportedGamesExecutablePassesOnlyAsOurLaunchersApphost()
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-test-" ).FullName;
		try
		{
			byte[] Apphost( string path ) => [.. Pe, .. System.Text.Encoding.UTF8.GetBytes( path + "\0" )];
			var files = new Dictionary<string, byte[]>
			{
				["Space Game.exe"] = Apphost( "bin\\managed\\frtbox-standalone.dll" ),
				["Other.exe"] = Apphost( "bin\\managed\\something-else.dll" ),
				["Unmarked.exe"] = Pe,
				["bin/managed/frtbox-standalone.dll"] = Pe,
				["bin/managed/Elsewhere.exe"] = Apphost( "bin\\managed\\frtbox-standalone.dll" ),
				["assets/.bin/package.local.game.dll"] = Pe,
				["Space Game Server.exe"] = Apphost( "bin\\managed\\frtbox-standalone-server.dll" ),
				["bin/managed/frtbox-standalone-server.dll"] = Pe,
				["assets/nodes/data/tree.node"] = System.Text.Encoding.UTF8.GetBytes( "{\n  \"Name\": \"Oak tree\",\n  \"Tier\": 1\n}\n" ),
				["assets/nodes/data/addon.node"] = Pe,
				["assets/nodes/data/raw.node"] = [0x01, 0x00, 0x02, 0x03],
				["bin/managed/tree.node"] = System.Text.Encoding.UTF8.GetBytes( "{ }" ),
			};
			foreach ( var (rel, bytes) in files )
			{
				var full = Path.Combine( dir, rel );
				Directory.CreateDirectory( Path.GetDirectoryName( full )! );
				File.WriteAllBytes( full, bytes );
			}

			var index = DependencyIndex.Parse( """{ "Components": [] }""" );
			var found = new BuildAuditor( Shipped, dir, index, ["frtbox-standalone", "frtbox-standalone-server"] ).Run().Select( x => $"{x.RuleId} {x.Path}" ).ToList();

			CollectionAssert.AreEquivalent( new[]
			{
				"build.unlisted-binary Other.exe",
				"build.unlisted-binary Unmarked.exe",
				// Its path buffer names the launcher relative to the build root, so only an executable at the root is the game
				"build.unlisted-binary bin/managed/Elsewhere.exe",
				"build.unlisted-binary assets/.bin/package.local.game.dll",
				"build.unlisted-binary assets/nodes/data/addon.node",
				"build.unlisted-binary assets/nodes/data/raw.node",
				"build.unlisted-binary bin/managed/tree.node",
			}, found, string.Join( "\n", found ) );

			File.Delete( Path.Combine( dir, "bin", "managed", "frtbox-standalone.dll" ) );
			found = new BuildAuditor( Shipped, dir, index, ["frtbox-standalone", "frtbox-standalone-server"] ).Run().Select( x => $"{x.RuleId} {x.Path}" ).ToList();
			CollectionAssert.Contains( found, "build.unlisted-binary Space Game.exe" );
		}
		finally
		{
			Directory.Delete( dir, true );
		}
	}


	[TestMethod]
	public void BinaryUnderATextExtensionStillNeedsProvenance()
	{
		var repo = new MemoryRepo()
			.AddBinary( "game/data.json" )
			.AddBinary( "game/core/resource/strings.res" )
			.AddBinary( "game/_redist/thing.vdf" )
			.AddBinary( "docs/notes.txt" )
			.Add( "game/ok.json", "{}" );
		var f = Audit( repo, "asset.no-provenance" );
		CollectionAssert.AreEquivalent( new[] { "game/data.json", "game/core/resource/strings.res", "game/_redist/thing.vdf", "docs/notes.txt" }, f.Select( x => x.Path ).ToArray() );
		Assert.IsTrue( f.All( x => x.Message.StartsWith( "binary file" ) ) );
	}

	[TestMethod]
	public void GitClassifiesEveryFile()
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-git-" ).FullName;
		try
		{
			File.WriteAllBytes( Path.Combine( dir, "data.json" ), [.. Pe, 0, 0, 0, 0] );
			File.WriteAllBytes( Path.Combine( dir, "utf16.txt" ), [0xFF, 0xFE, (byte)'h', 0, (byte)'i', 0] );
			File.WriteAllBytes( Path.Combine( dir, "bom.bin.txt" ), [0xFF, 0xFE, .. Pe] );
			File.WriteAllText( Path.Combine( dir, "plain.vdf" ), "\"key\" \"value\"\n" );
			Directory.CreateDirectory( Path.Combine( dir, "sub" ) );
			File.WriteAllBytes( Path.Combine( dir, "sub", "engine2.dll" ), Pe );
			File.WriteAllText( Path.Combine( dir, ".gitattributes" ), "data.json diff\nsub/** diff\n" );
			Git( dir, "init", "-q" );
			File.WriteAllText( Path.Combine( dir, ".git", "info", "attributes" ), "*.dll text diff\n" );
			Git( dir, "add", "." );

			var files = new GitRepo( dir ).Files.ToDictionary( f => f.Path, f => f.IsBinary );
			Assert.IsTrue( files["data.json"], "a binary named .json is binary, whatever .gitattributes says" );
			Assert.IsTrue( files["sub/engine2.dll"], "a binary under an attribute glob is binary" );
			Assert.IsFalse( files["utf16.txt"], "UTF-16 with a byte order mark is text" );
			Assert.IsTrue( files["bom.bin.txt"], "a byte order mark in front of binary data does not make it text" );
			Assert.IsFalse( files["plain.vdf"] );
			Assert.AreEqual( "hi", new GitRepo( dir ).ReadText( "utf16.txt" ) );
		}
		finally
		{
			foreach ( var f in Directory.EnumerateFiles( dir, "*", SearchOption.AllDirectories ) ) File.SetAttributes( f, FileAttributes.Normal );
			Directory.Delete( dir, true );
		}
	}

	static void Git( string dir, params string[] args )
	{
		var psi = new ProcessStartInfo( "git" ) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach ( var a in args ) psi.ArgumentList.Add( a );
		using var p = Process.Start( psi )!;
		p.WaitForExit();
		Assert.AreEqual( 0, p.ExitCode, p.StandardError.ReadToEnd() );
	}


	const string ArtRule = """
		{ "id": "t.ref", "kind": "art-reference", "explanation": "x", "message": "{match}", "ignoreCase": true,
		  "artRoots": [ "game/addons/content/Assets" ],
		  "prefixes": [ "models/sbox", "models/citizen*" ],
		  "sharedPrefixes": [ "weapons/m4a1" ],
		  "sourceExtensions": [ ".tga" ],
		  "exclude": [ "game/addons/content/**" ] }
		""";

	[TestMethod]
	public void ArtReferencesSurviveDeletingTheArt()
	{
		var scene = """
			{ "a": "models/sbox/props/crate.vmdl",
			  "b": "models/citizen_human/human.vmdl",
			  "c": "weapons/m4a1/m4a1.prefab",
			  "d": "weapons/m4a1/w_m4a1.vmdl",
			  "e": "weapons/m4a1/gone.vmdl",
			  "f": "weapons/m4a1/textures/m4a1_color.tga",
			  "g": "models/sboxing/ours.vmdl" }
			""";
		var withArt = new MemoryRepo()
			.Add( "game/addons/sandbox/Assets/scenes/a.scene", scene )
			.Add( "game/addons/sandbox/Assets/weapons/m4a1/m4a1.prefab", "{}" )
			.Add( "game/addons/content/Assets/weapons/m4a1/w_m4a1.vmdl", "{}" )
			.Add( "game/addons/content/Assets/models/sbox/props/crate.vmdl", "{}" );
		var withoutArt = new MemoryRepo()
			.Add( "game/addons/sandbox/Assets/scenes/a.scene", scene )
			.Add( "game/addons/sandbox/Assets/weapons/m4a1/m4a1.prefab", "{}" );

		string[] expected = ["models/sbox/props/crate.vmdl", "models/citizen_human/human.vmdl", "weapons/m4a1/w_m4a1.vmdl", "weapons/m4a1/gone.vmdl"];
		foreach ( var repo in new[] { withArt, withoutArt } )
		{
			var f = new RepoAuditor( Rules( ArtRule ), repo ).Run();
			CollectionAssert.AreEqual( expected, f.Where( x => x.Severity == Severity.Error ).Select( x => x.Message ).ToArray() );
		}
	}

	[TestMethod]
	public void ArtFoldersWithoutAPrefixAreReported()
	{
		var repo = new MemoryRepo()
			.Add( "game/addons/content/Assets/models/sbox/a.vmdl", "{}" )
			.Add( "game/addons/content/Assets/weapons/m4a1/b.vmdl", "{}" )
			.Add( "game/addons/content/Assets/sounds/new_pack/c.sound", "{}" )
			.Add( "game/addons/content/Assets/models/loose.vmdl", "{}" );
		var f = new RepoAuditor( Rules( ArtRule ), repo ).Run();
		CollectionAssert.AreEqual( new[] { "models/loose.vmdl", "sounds/new_pack" },
			f.Where( x => x.Severity == Severity.Warning ).Select( x => x.Message.Split( '\'' )[1] ).ToArray() );
	}

	[TestMethod]
	public void ShippedArtReferenceCoversTheContentAddon()
	{
		var repo = new MemoryRepo()
			.Add( "game/addons/flatgrass/Assets/maps/flatgrass/flatgrass.scene", """{ "Model": "models/sbox/nature/tree.vmdl", "Mat": "materials/sbox/ground/grass.vmat", "Gun": "weapons/physgun/w_physgun.vmdl", "P": "models/player/body.vmdl" }""" )
			.Add( "game/addons/sandbox/Assets/weapons/Physgun/physgun.prefab", "{}" );
		Assert.AreEqual( 1, Audit( repo, "art.facepunch-reference" ).Count( x => x.Severity == Severity.Error ) );
	}


	[TestMethod]
	public void ValveHeaderVariants()
	{
		var repo = new MemoryRepo()
			.Add( "game/core/shaders/a.fxc", "//== (c) Valve Corporation, All rights reserved. ==\nint a;" )
			.Add( "game/core/shaders/b.fxc", "//== Copyright Valve Software, All rights reserved. ==\nint b;" )
			.Add( "game/core/shaders/c.fxc", "//== © Valve Corporation ==\nint c;" )
			.Add( "game/core/shaders/d.fxc", "// Valve Corporation. All rights reserved.\nint d;" )
			.Add( "game/core/shaders/e.hlsl", "// Copyright (c) Facepunch. All Rights Reserved.\nint e;" );
		var f = Audit( repo, "copyright.valve", "copyright.unlicensed" );
		CollectionAssert.AreEquivalent( new[]
		{
			"copyright.valve game/core/shaders/a.fxc", "copyright.valve game/core/shaders/b.fxc", "copyright.valve game/core/shaders/c.fxc",
			"copyright.unlicensed game/core/shaders/d.fxc",
		}, f.Select( x => $"{x.RuleId} {x.Path}" ).ToArray() );
	}


	[TestMethod]
	public void AuditFolderIsStillAuditedForBinaries()
	{
		var repo = new MemoryRepo()
			.AddBinary( "engine/Tools/FrtboxAudit/sneaky.dll" )
			.AddBinary( "engine/Tools/FrtboxAudit/bundle.zip" )
			.Add( "engine/Tools/FrtboxAudit/Patterns.cs", "var host = \"https://sbox.game/api\";" );
		var f = Audit( repo, "binary.executable", "binary.archive", "service.host" );
		CollectionAssert.AreEquivalent( new[] { "binary.executable engine/Tools/FrtboxAudit/sneaky.dll", "binary.archive engine/Tools/FrtboxAudit/bundle.zip" },
			f.Select( x => $"{x.RuleId} {x.Path}" ).ToArray() );
	}


	[TestMethod]
	public void DescriptorSourcesResolveAgainstTrackedFiles()
	{
		var repo = new MemoryRepo()
			.Add( "game/core/materials/a.vmat", "\"TextureColor\" \"materials/a_color.tga\"\n\"TextureNormal\" \"materials/ours_normal.tga\"" )
			.Add( "game/core/materials/ours_normal.tga", "fake" )
			.Add( "game/addons/sandbox/Assets/sounds/pop.sound", "{ \"Sounds\": [ \"sounds/pop.vsnd\" ] }" )
			.Add( "game/addons/sandbox/Assets/sounds/pop.wav", "fake" )
			.Add( "game/addons/sandbox/Assets/sounds/hiss.sound", "{ \"Sounds\": [ \"sounds/hiss.vsnd\" ] }" )
			.Add( "game/addons/sandbox/Assets/models/m.vmdl", "filename = \"mesh.fbx\"" )
			.Add( "game/addons/sandbox/Assets/models/mesh.fbx", "fake" );
		var f = Audit( repo, "art.untracked-source" );
		CollectionAssert.AreEquivalent( new[] { "game/core/materials/a.vmat:1 materials/a_color.tga", "game/addons/sandbox/Assets/sounds/hiss.sound:1 sounds/hiss.vsnd" },
			f.Select( x => $"{x.Path}:{x.Line} {x.Message.Replace( "references untracked source ", "" )}" ).ToArray() );
		Assert.IsTrue( f.All( x => x.Severity == Severity.Warning ) );
	}

	[TestMethod]
	public void RestrictedNotices()
	{
		var repo = new MemoryRepo()
			.Add( "game/addons/sandbox/THIRD_PARTY_NOTICES", "certain assets are NOT covered by the MIT License.\n\nThese assets MAY NOT be:\n- Redistributed in any form" )
			.Add( "LICENSE.md", "Those components are not covered by the MIT license above." )
			.Add( "game/thirdpartylegalnotices/licenses/oculus-lipsync", "may not be redistributed" )
			.Add( "src/a.cs", "var s = \"may not be redistributed\"; // fine in a string" );
		var f = Audit( repo, "license.restricted-notice" );
		Assert.AreEqual( "game/addons/sandbox/THIRD_PARTY_NOTICES", f.Single().Path );
	}


	[TestMethod]
	[DataRow( """{ "id": "a", "kind": "content", "explanation": "x", "regex": [ "(unclosed" ] }""", "bad regex" )]
	[DataRow( """{ "id": "a", "kind": "path", "explanation": "x", "patterns": [ "*.{dll,exe" ] }""", "unbalanced" )]
	[DataRow( """{ "id": "a", "kind": "content", "explanation": "x", "regex": [ "x" ], "scopes": [ { "include": [ "a}" ] } ] }""", "unbalanced" )]
	[DataRow( """{ "id": "a", "kind": "nuget", "explanation": "x", "packages": [ { "id": "X", "verdict": "Deny" } ] }""", "unknown verdict" )]
	[DataRow( """{ "id": "a", "kind": "nuget", "explanation": "x", "packages": [ { "id": "X", "verdict": "deny", "versions": [ "1.0" ] } ] }""", "only an allow verdict" )]
	[DataRow( """{ "id": "a", "kind": "nuget", "explanation": "x", "packages": [ { "id": "X", "verdict": "allow", "versions": [ " " ] } ] }""", "blank version" )]
	[DataRow( """{ "id": "a", "kind": "content", "explanation": "x", "regex": [ "x" ] }, { "id": "b", "kind": "provenance", "explanation": "x", "patterns": [ "*.png" ], "skipIfFlaggedBy": [ "nope" ] }""", "unknown rule" )]
	public void BadRulesAreRejected( string rules, string message )
	{
		var e = Assert.ThrowsException<InvalidDataException>( () => Rules( rules ) );
		StringAssert.Contains( e.Message, message );
	}

	[TestMethod]
	[DataRow( """{ "kind": "Component", "component": "Qt6", "patterns": [ "Qt6*.dll" ] }""", "unknown kind" )]
	[DataRow( """{ "kind": "component", "patterns": [ "Qt6*.dll" ] }""", "needs a component" )]
	[DataRow( """{ "kind": "own", "component": "Qt6", "patterns": [ "*" ] }""", "only kind component" )]
	[DataRow( """{ "kind": "steamworks", "patterns": [] }""", "no patterns" )]
	[DataRow( """{ "kind": "steamworks", "patterns": [ "steam_api64.dll" ], "sha256": [ "ABC" ] }""", "SHA-256" )]
	[DataRow( """{ "component": "dotnet", "company": "[", "patterns": [ "System.*.dll" ] }""", "bad regex" )]
	[DataRow( """{ "kind": "forwarder", "company": "^us$", "patterns": [ "sbox.exe" ] }""", "needs a company and a product" )]
	[DataRow( """{ "kind": "own", "product": "^us$", "patterns": [ "*" ] }""", "only kind forwarder" )]
	[DataRow( """{ "kind": "forwarder", "company": "^us$", "product": "(", "patterns": [ "sbox.exe" ] }""", "bad regex" )]
	public void BadAllowEntriesAreRejected( string entry, string message )
	{
		var e = Assert.ThrowsException<InvalidDataException>( () => Rules( "", $"\"build\": {{ \"allow\": [ {entry} ] }}," ) );
		StringAssert.Contains( e.Message, message );
	}

	[TestMethod]
	public void SelectorsThatMatchNothingAreReported()
	{
		var rules = Rules( """
			{ "id": "t.host", "kind": "content", "explanation": "x", "regex": [ "x" ], "exclude": [ "game/thirdpartylegalnotice/**" ],
			  "scopes": [ { "include": [ "*.cs", "*.rzor" ] } ] },
			{ "id": "t.unused", "kind": "unused-pattern", "severity": "warning", "explanation": "x" }
			""", "\"contentExclude\": [ \"engine/Tools/FrtboxAudit/**\" ]," );
		var repo = new MemoryRepo().Add( "src/a.cs", "class A {}" ).Add( "game/thirdpartylegalnotices/x.json", "{}" );
		var f = new RepoAuditor( rules, repo ).Run().Where( x => x.RuleId == "t.unused" ).Select( x => x.Message ).ToList();
		CollectionAssert.AreEquivalent( new[]
		{
			"contentExclude 'engine/Tools/FrtboxAudit/**' matches no tracked file",
			"t.host exclude 'game/thirdpartylegalnotice/**' matches no tracked file",
			"t.host scope include '*.rzor' matches no tracked file",
		}, f );
	}

	[TestMethod]
	public void ProvenanceEntryCoveringEverythingIsRejected()
	{
		var manifest = """{ "Assets": [ { "Path": "**", "Origin": "x", "Author": "y", "License": "MIT" }, { "Path": "**/*", "Origin": "x", "Author": "y", "License": "MIT" } ] }""";
		var repo = new MemoryRepo().Add( "game/thirdpartylegalnotices/asset_provenance.json", manifest ).AddBinary( "game/x.png" );
		var f = Audit( repo, "asset.no-provenance", "asset.provenance-invalid" );
		Assert.AreEqual( "game/x.png", f.Single( x => x.RuleId == "asset.no-provenance" ).Path );
		Assert.AreEqual( 2, f.Count( x => x.RuleId == "asset.provenance-invalid" && x.Message.Contains( "too broad" ) ) );
	}

	[TestMethod]
	public void RuleWildcardThatSelectsNothingIsAUsageError()
	{
		var main = typeof( RuleSet ).Assembly.EntryPoint!;
		var output = Console.Out;
		var error = Console.Error;
		try
		{
			Console.SetOut( TextWriter.Null );
			using var stderr = new StringWriter();
			Console.SetError( stderr );
			var code = (int)main.Invoke( null, [new[] { "repo", "--root", RepoRoot(), "--rule", "servce.*" }] )!;
			Assert.AreEqual( 2, code );
			StringAssert.Contains( stderr.ToString(), "servce.*" );
		}
		finally
		{
			Console.SetOut( output );
			Console.SetError( error );
			Console.OutputEncoding = Encoding.UTF8;
		}
	}

	[TestMethod]
	public void FilteredRunReportsTheSelectedRulesUnusedSelectors()
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-git-" ).FullName;
		var output = Console.Out;
		try
		{
			File.WriteAllText( Path.Combine( dir, "a.cs" ), "class A {}" );
			var rulesPath = Path.Combine( dir, "rules.json" );
			File.WriteAllText( rulesPath, "{" + Common + """
				"rules": [
					{ "id": "t.host", "kind": "content", "explanation": "x", "regex": [ "x" ], "scopes": [ { "include": [ "*.rzor" ] } ] },
					{ "id": "t.unused", "kind": "unused-pattern", "explanation": "x" }
				] }
				""" );
			Git( dir, "init", "-q" );
			Git( dir, "add", "." );

			using var stdout = new StringWriter();
			Console.SetOut( stdout );
			var code = (int)typeof( RuleSet ).Assembly.EntryPoint!.Invoke( null, [new[] { "repo", "--root", dir, "--rules", rulesPath, "--rule", "t.host" }] )!;
			Assert.AreEqual( 1, code, stdout.ToString() );
			StringAssert.Contains( stdout.ToString(), "t.host scope include '*.rzor' matches no tracked file" );
		}
		finally
		{
			Console.SetOut( output );
			Console.OutputEncoding = Encoding.UTF8;
			foreach ( var f in Directory.EnumerateFiles( dir, "*", SearchOption.AllDirectories ) ) File.SetAttributes( f, FileAttributes.Normal );
			Directory.Delete( dir, true );
		}
	}


	[TestMethod]
	public void BaselineReportsOnlyNewFindings()
	{
		var before = new List<Finding>
		{
			new( "service.host", Severity.Error, "a.cs", 10, "Facepunch online service sbox.game", "var u = \"https://sbox.game\";" ),
			new( "art.facepunch-path", Severity.Error, "game/addons/citizen/a.vmdl", 0, "Facepunch art (game/addons/citizen/**)", null ),
		};
		var json = Report.Json( "repo", "x", 2, Shipped.Rules, before );

		var after = new List<Finding>
		{
			new( "service.host", Severity.Error, "a.cs", 14, "Facepunch online service sbox.game", "var u = \"https://sbox.game\";" ), // moved lines
			new( "service.host", Severity.Error, "a.cs", 20, "Facepunch online service sbox.game", "var u = \"https://sbox.game\";" ), // a second copy
			new( "art.facepunch-path", Severity.Error, "game/addons/citizen/a.vmdl", 0, "Facepunch art (game/addons/citizen/**)", null ),
			new( "service.host", Severity.Error, "b.cs", 3, "Facepunch online service asset.party", "x" ),
		};
		var fresh = Baseline.NewSince( after, json );
		CollectionAssert.AreEqual( new[] { "a.cs:20", "b.cs:3" }, fresh.Select( x => $"{x.Path}:{x.Line}" ).ToArray() );
		Assert.ThrowsException<InvalidDataException>( () => Baseline.NewSince( after, "{}" ) );
	}


	[TestMethod]
	public void ApiCallsAreServiceDependenciesNotDocLinks()
	{
		var repo = new MemoryRepo().Add( "engine/Api.cs", "var u = \"https://sbox.game/api/packages\";\nvar d = \"https://sbox.game/dev/doc/x\";" );
		Assert.AreEqual( 1, Audit( repo, "service.host" ).Single().Line );
		Assert.AreEqual( 2, Audit( repo, "service.doc-link" ).Single().Line );
	}

	[TestMethod]
	public void ShaderDescriptionsAreBranding()
	{
		var repo = new MemoryRepo().Add( "game/core/shaders/sprite.shader", "HEADER\n{\n\tDescription = \"Sprite Shader for S&box\";\n}" );
		Assert.AreEqual( 3, Audit( repo, "branding.text" ).Single().Line );
	}

	[TestMethod]
	public void GlobSyntax()
	{
		Assert.IsTrue( new Glob( "/LICENSE.md" ).IsMatch( "LICENSE.md" ) );
		Assert.IsFalse( new Glob( "/LICENSE.md" ).IsMatch( "game/addons/sandbox/LICENSE.md" ) );
		Assert.IsTrue( new Glob( "LICENSE.md" ).IsMatch( "game/addons/sandbox/LICENSE.md" ) );
		Assert.ThrowsException<ArgumentException>( () => new Glob( "*.{dll" ) );
		Assert.ThrowsException<ArgumentException>( () => new Glob( "a}" ) );
	}

	[TestMethod]
	public void Utf16ByteOrderMarks()
	{
		Assert.IsTrue( GitRepo.HasUtf16Bom( [0xFF, 0xFE] ) );
		Assert.IsTrue( GitRepo.HasUtf16Bom( [0xFE, 0xFF] ) );
		Assert.IsFalse( GitRepo.HasUtf16Bom( "MZ"u8 ) );

		byte[] text = [0xFF, 0xFE, (byte)'h', 0, (byte)'i', 0, (byte)'\r', 0, (byte)'\n', 0, (byte)'\t', 0];
		byte[] controls = [0xFF, 0xFE, (byte)'h', 0, 0x01, 0, 0x02, 0];
		Assert.IsFalse( GitRepo.IsBinaryContent( text, () => text ) );
		Assert.IsTrue( GitRepo.IsBinaryContent( controls, () => controls ) );
		Assert.IsTrue( GitRepo.IsBinaryContent( "ab\0cd"u8, () => throw new InvalidOperationException( "no BOM, so the head decides" ) ) );
		Assert.IsFalse( GitRepo.IsBinaryContent( "plain"u8, () => throw new InvalidOperationException() ) );
	}

	[TestMethod]
	public void FilteringToTheUnlicensedRuleStillSkipsValveHeaders()
	{
		var repo = new MemoryRepo().Add( "game/core/shaders/a.fxc", "// Copyright (c) Valve Corporation, All rights reserved. ===\nint a;" );
		Assert.AreEqual( 0, Audit( repo, "copyright.unlicensed" ).Count );
	}

	[TestMethod]
	public void OnlySoleFacepunchCopyrightLinesAreSkipped()
	{
		var repo = new MemoryRepo()
			.Add( "a.hlsl", "// Copyright (c) Facepunch. All Rights Reserved.\nint a;" )
			.Add( "b.hlsl", "// Copyright (c) 2026 Facepunch Studios Ltd. All rights reserved. ====\nint b;" )
			.Add( "c.hlsl", "// Copyright (c) Facepunch Studios and NVIDIA Corporation. All rights reserved.\nint c;" )
			.Add( "d.hlsl", "// Copyright Acme Corp. Copyright Facepunch. All rights reserved.\nint d;" );
		CollectionAssert.AreEquivalent( new[] { "c.hlsl", "d.hlsl" }, Audit( repo, "copyright.unlicensed" ).Select( x => x.Path ).ToArray() );
	}


	internal static byte[] Zip( params (string Name, byte[] Data)[] entries )
	{
		using var ms = new MemoryStream();
		using ( var zip = new System.IO.Compression.ZipArchive( ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true ) )
		{
			foreach ( var (name, data) in entries )
			{
				using var s = zip.CreateEntry( name, System.IO.Compression.CompressionLevel.NoCompression ).Open();
				s.Write( data );
			}
		}
		return ms.ToArray();
	}

	static byte[] MarkEncrypted( byte[] zip )
	{
		var b = (byte[])zip.Clone();
		for ( int i = 0; i + 4 <= b.Length; i++ )
		{
			if ( b[i] != 'P' || b[i + 1] != 'K' ) continue;
			if ( b[i + 2] == 3 && b[i + 3] == 4 ) b[i + 6] |= 1;   // local file header: flags at +6
			if ( b[i + 2] == 1 && b[i + 3] == 2 ) b[i + 8] |= 1;   // central directory header: flags at +8
		}
		return b;
	}

	[TestMethod]
	public void BuildAuditsInsideContainersAndReportsOpaqueOnes()
	{
		var dir = Directory.CreateTempSubdirectory( "frtbox-audit-test-" ).FullName;
		try
		{
			var inner = Zip( ("lib/engine2.dll", Pe), ("readme.txt", "hi"u8.ToArray()) );
			var files = new Dictionary<string, byte[]>
			{
				["natives.zip"] = Zip( ("win64/engine2.dll", Pe), ("win64/box3d.dll", Pe), ("models/x.vmdl_c", [1]) ),
				["tools.jar"] = Zip( ("com/acme/Thing.class", [0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 52]) ),
				["Facepunch.Thing.nupkg"] = Zip( ("lib/net10.0/Facepunch.Thing.dll", Pe) ),
				["outer.zip"] = Zip( ("inner.zip", inner) ),
				["deep.zip"] = Zip( ("a.zip", Zip( ("b.zip", inner) )) ),
				["sealed.zip"] = MarkEncrypted( Zip( ("secret.dll", Pe) ) ),
				["broken.zip"] = [(byte)'P', (byte)'K', 3, 4, 9, 9, 9, 9],
				["ours.zip"] = Zip( ("Sandbox.Engine.dll", []), ("data/config.json", "{}"u8.ToArray()) ),
				["game.wasm"] = "\0asm\x01\0\0\0"u8.ToArray(),
				["engine2.pdb"] = "Microsoft C/C++ MSF 7.00\r\n\u001aDS\0\0\0"u8.ToArray(),
				["Sandbox.Engine.pdb"] = "BSJB"u8.ToArray(),
				["natives.7z"] = [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C, 0, 4],
				["natives.tar.gz"] = [0x1F, 0x8B, 8, 0, 0, 0, 0, 0],
			};
			foreach ( var (rel, bytes) in files ) File.WriteAllBytes( Path.Combine( dir, rel ), bytes );

			var index = DependencyIndex.Parse( """{ "Components": [ { "Name": "Box3D", "License": "MIT" } ] }""" );
			var found = new BuildAuditor( Shipped, dir, index, ["Sandbox.Engine"] ).Run().Select( x => $"{x.RuleId} {x.Path}" ).ToList();

			CollectionAssert.AreEquivalent( new[]
			{
				"build.denied-binary natives.zip!/win64/engine2.dll",
				"build.compiled-asset natives.zip!/models/x.vmdl_c",
				"build.unlisted-binary tools.jar!/com/acme/Thing.class",
				"build.unlisted-binary Facepunch.Thing.nupkg!/lib/net10.0/Facepunch.Thing.dll",
				"build.denied-binary outer.zip!/inner.zip!/lib/engine2.dll",
				"build.opaque-container deep.zip!/a.zip!/b.zip",
				"build.opaque-container sealed.zip!/secret.dll",
				"build.unlisted-binary sealed.zip!/secret.dll",
				"build.opaque-container broken.zip",
				"build.unlisted-binary game.wasm",
				"build.denied-binary engine2.pdb",
				"build.opaque-container natives.7z",
				"build.opaque-container natives.tar.gz",
			}, found, string.Join( "\n", found ) );
		}
		finally
		{
			Directory.Delete( dir, true );
		}
	}


	[TestMethod]
	public void UnusedIncludesAreErrorsAndUnusedExcludesWarnings()
	{
		var rules = Rules( """
			{ "id": "t.nuget", "kind": "nuget", "explanation": "x", "exclude": [ "nowhere/**" ], "scopes": [ { "include": [ "*.csporj" ], "contexts": [ "code" ] } ], "packages": [] },
			{ "id": "t.art", "kind": "art-reference", "explanation": "x", "prefixes": [ "models/sbox" ], "artRoots": [ "game/addons/cotnent/Assets" ] },
			{ "id": "t.unused", "kind": "unused-pattern", "explanation": "x" }
			""" );
		var repo = new MemoryRepo().Add( "engine/a/a.csproj", "<Project />" );
		var f = new RepoAuditor( rules, repo ).Run().Where( x => x.RuleId == "t.unused" ).ToList();
		CollectionAssert.AreEquivalent( new[]
		{
			"Error t.nuget scope include '*.csporj' matches no tracked file",
			"Error t.art art root 'game/addons/cotnent/Assets' matches no tracked file",
			"Warning t.nuget exclude 'nowhere/**' matches no tracked file",
		}, f.Select( x => $"{x.Severity} {x.Message}" ).ToArray() );
	}

	[TestMethod]
	[DataRow( "**", false )]
	[DataRow( "*.*", false )]
	[DataRow( "**/*.*", false )]
	[DataRow( "**/*.png", false )]
	[DataRow( "game/**", false )]
	[DataRow( "game/addons/**", false )]
	[DataRow( "game/addons/menu/**", true )]
	[DataRow( "engine/ThirdParty/Topten.RichTextKit/Resources/*.trie", true )]
	[DataRow( "game/addons/menu/Assets/ui/citizen-backdrop.webp", true )]
	[DataRow( "/icon.png", true )]
	[DataRow( "ui/icon.png", true )]
	[DataRow( "**/logo.png", false )]
	[DataRow( "icon.png", false )]
	[DataRow( "game/**/icon.png", false )]
	[DataRow( "game/*/menu/icon.png", false )]
	public void ProvenanceEntriesMustBeSpecific( string pattern, bool specific ) => Assert.AreEqual( specific, Glob.IsSpecific( pattern ) );

	[TestMethod]
	public void ANameOnlyProvenanceEntryCoversNothing()
	{
		var manifest = """{ "Assets": [ { "Path": "icon.png", "Origin": "x", "Author": "y", "License": "MIT" }, { "Path": "/icon.png", "Origin": "x", "Author": "y", "License": "MIT" } ] }""";
		var repo = new MemoryRepo().Add( "game/thirdpartylegalnotices/asset_provenance.json", manifest ).AddBinary( "ui/icon.png" ).AddBinary( "icon.png" );
		var f = Audit( repo, "asset.no-provenance", "asset.provenance-invalid" );
		Assert.AreEqual( "ui/icon.png", f.Single( x => x.RuleId == "asset.no-provenance" ).Path );
		StringAssert.Contains( f.Single( x => x.RuleId == "asset.provenance-invalid" ).Message, "'icon.png' is too broad" );
	}

	[TestMethod]
	public void FilteredRunsStillCheckTheSelectedRulesSelectors()
	{
		var rules = Rules( """
			{ "id": "t.host", "kind": "content", "explanation": "x", "regex": [ "x" ], "scopes": [ { "include": [ "*.rzor" ] } ] },
			{ "id": "t.other", "kind": "content", "explanation": "x", "regex": [ "x" ], "scopes": [ { "include": [ "*.csporj" ] } ] },
			{ "id": "t.unused", "kind": "unused-pattern", "explanation": "x" }
			""" );
		var repo = new MemoryRepo().Add( "src/a.cs", "class A {}" );
		var f = new RepoAuditor( rules, repo, r => r.Id == "t.host" ).Run();
		Assert.AreEqual( "t.host scope include '*.rzor' matches no tracked file", f.Single().Message );
		Assert.AreEqual( "t.unused", f.Single().RuleId );
	}

	[TestMethod]
	public void CompiledSoundNamesUnderSharedFoldersAreNotArtReferences()
	{
		var repo = new MemoryRepo()
			.Add( "game/addons/sandbox/Assets/weapons/rpg/sounds/rpg_fire.sound", "{ \"Sounds\": [ \"weapons/rpg/sounds/rpg_fire.vsnd\" ] }" )
			.Add( "game/addons/sandbox/Assets/weapons/rpg/rpg.prefab", "{ \"Model\": \"weapons/rpg/w_rpg_gone.vmdl\" }" );
		var f = Audit( repo, "art.facepunch-reference" );
		Assert.AreEqual( "game/addons/sandbox/Assets/weapons/rpg/rpg.prefab", f.Single().Path );
	}


	[TestMethod]
	public void ShipsThatNameNothingAnExportCanHoldAreReported()
	{
		var index = """
			{ "Components": [
				{ "Name": "Moved", "License": "MIT", "Ships": [ "core/shaders/old/thing.shader" ] },
				{ "Name": "Here", "License": "MIT", "Ships": [ "core/shaders/**/thing.slangh", "core/fonts/{a,b}.ttf" ] },
				{ "Name": "Native", "License": "MIT", "Ships": [ "bin/win64/ufbx.dll", "bin/linuxsteamrt64/libSDL3.so*" ] },
				{ "Name": "Ours", "License": "MIT", "Ships": [ "bin/managed/Frtbox.Thing.dll" ] },
				{ "Name": "Gone", "License": "MIT", "Ships": [ "bin/managed/Sandbox.Gone.dll" ] }
			] }
			""";
		var repo = new MemoryRepo()
			.Add( "game/thirdpartylegalnotices/dependency_index.json", index )
			.Add( "game/core/shaders/new/thing.slangh", "x" )
			.Add( "game/core/fonts/b.ttf", "x" )
			.Add( "engine/Frtbox.Thing/Frtbox.Thing.csproj", "<Project />" );

		var found = Audit( repo, "index.ships" ).Select( f => f.Message ).Order().ToArray();
		Assert.AreEqual( 2, found.Length, string.Join( "\n", found ) );
		StringAssert.Contains( found[0], "Gone: Ships 'bin/managed/Sandbox.Gone.dll'" );
		StringAssert.Contains( found[1], "Moved: Ships 'core/shaders/old/thing.shader' matches no tracked file" );
	}
}

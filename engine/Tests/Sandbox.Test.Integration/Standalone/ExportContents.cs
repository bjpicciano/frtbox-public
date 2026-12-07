using Editor;
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace StandaloneTests;

// Asked of the export StandaloneTest makes, since a second export only to ask it would double the suite's slowest test.
static class ExportContents
{
	public static void Check( string export )
	{
		Assert.IsFalse( Directory.EnumerateFiles( export, "*.cs", SearchOption.AllDirectories ).Any(), "Export shouldn't contain C# source" );
		Assert.IsFalse( Directory.EnumerateFiles( export, "*_c", SearchOption.AllDirectories ).Any(), "Export shouldn't contain compiled resources" );

		var managed = Path.Combine( export, "bin", "managed" );
		foreach ( var library in new[] { "SDL3.dll", "frtbox_assetlib.dll", "box3d.dll", "meshopt.dll" } )
			Assert.IsTrue( File.Exists( Path.Combine( export, "bin", "win64", library ) ), $"Export is missing bin/win64/{library}" );
		Assert.IsTrue( Directory.EnumerateFiles( Path.Combine( export, "shadercache" ), "*.slangout", SearchOption.AllDirectories ).Any(), "Export is missing its compiled shaders" );
		Assert.IsFalse( Directory.EnumerateFiles( Path.Combine( export, "bin", "win64" ), "slang*.dll" ).Any(), "Export shouldn't carry the shader compiler" );
		Assert.IsTrue( File.Exists( Path.Combine( export, "shadercache", "compiler.txt" ) ), "Export's shader records need compiler.txt to be found without Slang" );
		Assert.IsTrue( File.Exists( Path.Combine( managed, "hostfxr.dll" ) ) && File.Exists( Path.Combine( managed, "coreclr.dll" ) ), "Export is missing the .NET runtime" );
		Assert.IsNotNull( JsonNode.Parse( File.ReadAllText( Path.Combine( managed, "frtbox-standalone.runtimeconfig.json" ) ) )["runtimeOptions"]["includedFrameworks"], "The launcher's runtime config should name .NET as included" );
		Assert.IsTrue( File.Exists( Path.Combine( export, "bin", "win64", "steam_api64.dll" ) ), "A game with a Steam App ID ships the Steamworks redistributable" );
		Assert.IsTrue( File.Exists( Path.Combine( export, StandaloneExporter.LegalNoticesPath, "LICENSE.md" ) ), "Export is missing the engine's licence" );
		Assert.IsFalse( Directory.EnumerateFiles( managed, "Frtbox.Backend.Tools.dll" ).Any(), "Export shouldn't contain the editor's backend" );
	}

	public static string WriteIcon( string folder )
	{
		using var bitmap = new Bitmap( 32, 32 );
		bitmap.Clear( Color.Orange );
		var png = bitmap.ToPng();

		Directory.CreateDirectory( folder );
		var path = Path.Combine( folder, "game.ico" );
		using var w = new BinaryWriter( File.Create( path ) );
		w.Write( (short)0 ); w.Write( (short)1 ); w.Write( (short)1 );
		w.Write( (byte)32 ); w.Write( (byte)32 ); w.Write( (byte)0 ); w.Write( (byte)0 );
		w.Write( (short)1 ); w.Write( (short)32 ); w.Write( png.Length ); w.Write( 6 + 16 );
		w.Write( png );
		return path;
	}
}

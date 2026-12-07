using Frtbox.Audit;

namespace Frtbox.Audit.Tests;

[TestClass]
public class GlobTests
{
	[TestMethod]
	[DataRow( "*.dll", "a/b/Foo.DLL", true )]
	[DataRow( "*.dll", "a/b/foo.dll.meta", false )]
	[DataRow( "*.*_c", "models/a.vmdl_c", true )]
	[DataRow( "*.*_c", "models/a.vmdl", false )]
	[DataRow( "game/addons/citizen/**", "game/addons/citizen/x/y.vmdl", true )]
	[DataRow( "game/addons/citizen/**", "game/addons/citizenry/y.vmdl", false )]
	[DataRow( "game/addons/citizen/**", "other/game/addons/citizen/y.vmdl", false )]
	[DataRow( "**/models/citizen_*/**", "game/core/models/citizen_props/a.vmdl", true )]
	[DataRow( "*.{png,tga}", "x/y.TGA", true )]
	[DataRow( "{,lib}SDL3.{dll,so}", "libSDL3.so", true )]
	[DataRow( "{,lib}SDL3.{dll,so}", "SDL3.dll", true )]
	[DataRow( "{,lib}SDL3.{dll,so}", "xSDL3.dll", false )]
	[DataRow( "*.so.*", "lib/libfoo.so.1.2", true )]
	public void Matches( string pattern, string path, bool expected ) => Assert.AreEqual( expected, new Glob( pattern ).IsMatch( path ) );
}

[TestClass]
public class LicenseExpressionTests
{
	static readonly string[] Open = ["MIT", "BSD-3-Clause", "Apache-2.0", "SGI-B-2.0"];

	[TestMethod]
	[DataRow( "MIT", true )]
	[DataRow( "mit", true )]
	[DataRow( "Proprietary", false )]
	[DataRow( "", false )]
	[DataRow( null, false )]
	[DataRow( "MIT AND BSD-3-Clause AND SGI-B-2.0", true )]
	[DataRow( "MIT AND Proprietary", false )]
	[DataRow( "Proprietary OR MIT", true )]
	[DataRow( "Apache-2.0 WITH LLVM-exception", true )]
	[DataRow( "(MIT OR Proprietary) AND BSD-3-Clause", true )]
	public void Evaluates( string? expression, bool open ) => Assert.AreEqual( open, LicenseExpression.IsOpen( expression, Open ) );
}

[TestClass]
public class LexerTests
{
	static Ctx At( string text, string needle, Lang lang ) => SourceLexer.Classify( text, lang )[text.IndexOf( needle, StringComparison.Ordinal )];

	[TestMethod]
	public void CSharpCommentsStringsAndCode()
	{
		var src = "var a = \"in string\"; // in comment\n/* block\ncomment */ var b = 1;\n/// doc comment";
		Assert.AreEqual( Ctx.String, At( src, "in string", Lang.CSharp ) );
		Assert.AreEqual( Ctx.Comment, At( src, "in comment", Lang.CSharp ) );
		Assert.AreEqual( Ctx.Comment, At( src, "comment */", Lang.CSharp ) );
		Assert.AreEqual( Ctx.Code, At( src, "var b", Lang.CSharp ) );
		Assert.AreEqual( Ctx.Comment, At( src, "doc comment", Lang.CSharp ) );
	}

	[TestMethod]
	public void UrlInCodeIsNotAComment()
	{
		var razor = "<a href=https://example.com/x>link</a>";
		Assert.AreEqual( Ctx.Code, At( razor, "example.com", Lang.Razor ) );
	}

	[TestMethod]
	public void CSharpVerbatimRawAndCharLiterals()
	{
		var src = "var v = @\"line1 \"\" still\nline2\"; var q = '\"'; var after = 1; var r = \"\"\"\nraw \" text\n\"\"\"; var end = 2;";
		Assert.AreEqual( Ctx.String, At( src, "still", Lang.CSharp ) );
		Assert.AreEqual( Ctx.String, At( src, "line2", Lang.CSharp ) );
		Assert.AreEqual( Ctx.Code, At( src, "var after", Lang.CSharp ) );
		Assert.AreEqual( Ctx.String, At( src, "raw", Lang.CSharp ) );
		Assert.AreEqual( Ctx.Code, At( src, "var end", Lang.CSharp ) );
	}

	[TestMethod]
	public void RazorCommentsAndApostrophesInMarkup()
	{
		var src = "<p>Don't stop</p> @* hidden *@ <!-- html --> <b>shown</b>";
		Assert.AreEqual( Ctx.Code, At( src, "stop", Lang.Razor ) );
		Assert.AreEqual( Ctx.Comment, At( src, "hidden", Lang.Razor ) );
		Assert.AreEqual( Ctx.Comment, At( src, "html", Lang.Razor ) );
		Assert.AreEqual( Ctx.Code, At( src, "shown", Lang.Razor ) );
	}

	[TestMethod]
	public void OtherLanguages()
	{
		Assert.AreEqual( Ctx.Comment, At( "<a/><!-- note --><b/>", "note", Lang.Xml ) );
		Assert.AreEqual( Ctx.Code, At( "<a/><!-- note --><b/>", "<b/>", Lang.Xml ) );
		Assert.AreEqual( Ctx.Comment, At( "key: value # note", "note", Lang.Hash ) );
		Assert.AreEqual( Ctx.Code, At( "url: http://x/#anchor", "anchor", Lang.Hash ) );
		Assert.AreEqual( Ctx.Comment, At( "@echo off\nREM note\necho hi", "note", Lang.Bat ) );
		Assert.AreEqual( Ctx.Doc, At( "# Title\ntext", "text", Lang.Doc ) );
		Assert.AreEqual( Ctx.Code, At( "// not a comment in data", "not", Lang.Data ) );
	}

	[TestMethod]
	public void LanguageFromExtension()
	{
		var langs = new Dictionary<string, List<string>> { ["csharp"] = [".cs"], ["doc"] = [".md", ""] };
		Assert.AreEqual( Lang.CSharp, SourceLexer.LanguageFor( "a/B.CS", langs ) );
		Assert.AreEqual( Lang.Doc, SourceLexer.LanguageFor( "licenses/zlib", langs ) );
		Assert.AreEqual( Lang.Data, SourceLexer.LanguageFor( "a.vmdl", langs ) );
	}
}

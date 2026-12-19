using Borealis.Source2;
using Borealis.Content;
using Borealis.Shaders;
using System.IO;

namespace BorealisVulkanTests;

// Upstream's ShaderMovesTests.MovedShadersAreWhereTheTableSays expects every moved shader, so it is listed in ExpectedFailures; this is its check with the shaders we don't have named.
[TestClass]
public class ReauthoredShaderMovesTests
{
	// Deleted with Valve's copyright (ReplacedUpstreamPaths) and not re-authored, as nothing a project uses needs them
	static readonly HashSet<string> NotReauthored = new( StringComparer.OrdinalIgnoreCase )
	{
		"cs_compress_dxt5", "downsample_depth", "tools_2d_generic", "tools_light_probe", "tools_selection_outline",
		"tools_selection_stencil_copy", "tools_solid", "tools_textured_unlit",
		"tools_visualize_collision_mesh", "visualize_quad_overdraw", "debugoverlay_wireframe", "ui",
	};

	[TestMethod]
	public void MovedShadersAreWhereTheTableSays()
	{
		var core = ContentFiles.FindGame().Roots.FirstOrDefault( r => File.Exists( Path.Combine( r, "shaders", "sbox", "pass.slangh" ) ) );
		if ( core is null ) Missing.Content( "No core shaders" );
		var shaders = Path.Combine( core, "shaders" );

		var problems = new List<string>();
		foreach ( var (name, now) in ShaderAliases.Moved )
		{
			var there = File.Exists( Path.Combine( shaders, now + ".shader" ) );
			if ( NotReauthored.Contains( name ) )
			{
				if ( there ) problems.Add( $"{name}: re-authored at {now}.shader, so no longer one of NotReauthored" );
			}
			else if ( !there ) problems.Add( $"{name}: no {now}.shader" );
			if ( File.Exists( Path.Combine( shaders, name + ".shader" ) ) ) problems.Add( $"{name}: still at the top of core/shaders" );
			if ( !string.Equals( Path.GetFileName( now ), Path.GetFileName( name ), StringComparison.OrdinalIgnoreCase ) ) problems.Add( $"{name}: renamed to {now}, not only moved" );
			if ( ShaderAliases.Names.ContainsKey( name ) ) problems.Add( $"{name}: also a name standing for another shader" );
		}

		Assert.AreEqual( 0, problems.Count, string.Join( "\n", problems ) );
	}
}

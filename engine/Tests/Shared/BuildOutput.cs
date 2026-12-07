#nullable enable
using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

// Upstream's Missing has no word for a checkout whose executables weren't built: "build" in SBOX_TEST_REQUIRE makes that a failure, as its own words do for a GPU or content.
public static class BuildOutput
{
	static bool Required
	{
		get
		{
			var value = Environment.GetEnvironmentVariable( Missing.Variable );
			if ( string.IsNullOrWhiteSpace( value ) ) return false;
			foreach ( var part in value.Split( ',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries ) )
			{
				if ( part.Equals( "build", StringComparison.OrdinalIgnoreCase ) || part.Equals( "all", StringComparison.OrdinalIgnoreCase ) || part == "1" ) return true;
			}

			return false;
		}
	}

	public static void Require( string file, string? why = null )
	{
		if ( File.Exists( file ) ) return;
		why ??= $"{file} isn't built; run SboxBuild build";
		throw Required
			? new AssertFailedException( $"{why} ({Missing.Variable} requires the build here)" )
			: new AssertInconclusiveException( why );
	}
}

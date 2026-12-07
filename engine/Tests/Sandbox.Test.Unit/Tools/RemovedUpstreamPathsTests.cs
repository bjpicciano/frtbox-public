using Facepunch;
using Facepunch.Frtbox;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ToolsTests;

[TestClass]
public class RemovedUpstreamPathsTests
{
	static readonly string[] Removed = ["game/addons/citizen", "game/addons/content/"];
	static readonly string[] Kept = ["game/addons/citizen/kept", "game/addons/content/kept.scss"];

	[TestMethod]
	[DataRow( "game/addons/citizen", true )]
	[DataRow( "game/addons/citizen/a.vmdl", true )]
	[DataRow( "game/addons/content/x/y.vmat", true )]
	[DataRow( "game/addons/citizens/a.vmdl", false )]
	[DataRow( "game/addons/contentpack/a.vmat", false )]
	[DataRow( "game/addons/menu/a.cs", false )]
	public void CoversWholePathSegmentsOnly( string path, bool covered )
	{
		Assert.AreEqual( covered, RemovedUpstreamPaths.Covers( Removed, path ) );
	}

	[TestMethod]
	[DataRow( "game/addons/citizen/a.vmdl", true )]
	[DataRow( "game/addons/citizen/kept/a.cs", false )]
	[DataRow( "game/addons/citizen/kept.cs", true )]
	[DataRow( "game/addons/content/kept.scss", false )]
	[DataRow( "game/addons/menu/a.cs", false )]
	public void KeptPathsAreNotCovered( string path, bool covered )
	{
		Assert.AreEqual( covered, RemovedUpstreamPaths.Covers( Removed, Kept, path ) );
	}

	// Long enough that git reads two files holding it as one file renamed
	const string Notice = "Permission is granted to use this\nline two of the notice\nline three of the notice\nline four of the notice\nline five of the notice\nline six of the notice\n";

	static Repo StoppedRebase()
	{
		var repo = new Repo();
		repo.Write( "game/addons/citizen/notice.txt", Notice + "the first holder" );
		repo.Write( "game/addons/citizen/edited.vmdl", "base" );
		repo.Write( "game/addons/citizen/untouched.vmdl", "base" );
		repo.Write( "game/addons/citizen/later/deleted_later.vmdl", "base" );
		repo.Write( "game/addons/content/both.vmat", "base" );
		repo.Write( "game/addons/citizen/kept/both.cs", "base" );
		repo.Write( "game/addons/menu/deleted_by_us.cs", "base" );
		repo.Write( "engine/conflict.cs", "base" );
		repo.Commit( "base" );

		repo.Git( "checkout", "-q", "-b", "upstream" );
		repo.Write( "game/addons/citizen/edited.vmdl", "upstream" );
		repo.Write( "game/addons/citizen/new [1].vmdl", "upstream" );
		repo.Write( "game/addons/content/both.vmat", "upstream" );
		repo.Write( "game/addons/citizen/kept/both.cs", "upstream" );
		repo.Write( "game/addons/citizen/kept/new.cs", "upstream" );
		repo.Write( "game/addons/menu/deleted_by_us.cs", "upstream" );
		repo.Write( "engine/conflict.cs", "upstream" );
		// Gone from the upstream being merged, as a removed path is from the commit strip-upstream makes
		repo.Git( "rm", "-q", "game/addons/citizen/notice.txt" );
		repo.Commit( "upstream" );

		repo.Git( "checkout", "-q", "-b", "ours", "main" );
		repo.Git( "rm", "-q", "game/addons/citizen/edited.vmdl", "game/addons/citizen/untouched.vmdl", "game/addons/citizen/notice.txt", "game/addons/menu/deleted_by_us.cs" );
		repo.Write( "notices/ours.txt", Notice + "another holder" );
		repo.Write( "game/addons/content/both.vmat", "ours" );
		repo.Write( "game/addons/citizen/kept/both.cs", "ours" );
		repo.Write( "engine/conflict.cs", "ours" );
		repo.Commit( "ours" );

		// Still tracked while the first commit replays, but a commit of ours deletes it, so it isn't reported as new
		repo.Git( "rm", "-q", "-r", "game/addons/citizen/later" );
		repo.Commit( "ours, later" );

		Assert.AreNotEqual( 0, repo.Run( "rebase", "upstream" ).ExitCode, "The rebase should have stopped on conflicts" );
		Assert.IsTrue( File.Exists( repo.Path( "game/addons/citizen/later/deleted_later.vmdl" ) ), "The rebase should have stopped on the first commit" );
		return repo;
	}

	[TestMethod]
	public void ResolvesOnlyModifyDeleteConflictsUnderRemovedPaths()
	{
		using var repo = StoppedRebase();

		var result = RemovedUpstreamPaths.Resolve( repo.Root, Removed, stays: Kept );

		Assert.AreEqual( "rebase", result.Operation );
		CollectionAssert.AreEqual( new[] { "game/addons/citizen/edited.vmdl" }, result.Deleted.ToArray() );
		CollectionAssert.AreEqual( new[] { "game/addons/content/both.vmat" }, result.LeftConflicted.ToArray() );
		CollectionAssert.AreEqual( new[] { "game/addons/citizen/new [1].vmdl" }, result.New.ToArray() );
		CollectionAssert.AreEqual( new[] { "notices/ours.txt" }, result.Paired.ToArray() );
		Assert.AreEqual( 0, result.Renamed.Count );

		Assert.IsFalse( File.Exists( repo.Path( "game/addons/citizen/edited.vmdl" ) ) );
		CollectionAssert.AreEquivalent( new[] { "engine/conflict.cs", "game/addons/citizen/kept/both.cs", "game/addons/content/both.vmat", "game/addons/menu/deleted_by_us.cs" }, repo.Unmerged() );
		Assert.IsTrue( File.Exists( repo.Path( "game/addons/citizen/kept/new.cs" ) ) );
	}

	sealed class Repo : IDisposable
	{
		public string Root { get; } = System.IO.Path.Combine( System.IO.Path.GetTempPath(), $"frtbox-removed-{Guid.NewGuid():N}" );

		public Repo()
		{
			Directory.CreateDirectory( Root );
			if ( Run( "init", "-q", "-b", "main" ).ExitCode != 0 ) Assert.Inconclusive( "git isn't available" );
			File.AppendAllText( Path( ".git/config" ), "[user]\n\tname = test\n\temail = test@example.invalid\n[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n\thooksPath = .no-hooks\n\teditor = true\n" );
		}

		public string Path( string rel ) => System.IO.Path.Combine( Root, rel );

		public void Write( string rel, string text )
		{
			Directory.CreateDirectory( System.IO.Path.GetDirectoryName( Path( rel ) ) );
			File.WriteAllText( Path( rel ), text + "\n" );
		}

		public void Commit( string message )
		{
			Git( "add", "-A" );
			Git( "commit", "-q", "-m", message );
		}

		public string[] Unmerged() => Git( "diff", "--name-only", "--diff-filter=U" ).Split( '\n', StringSplitOptions.RemoveEmptyEntries );

		public string Git( params string[] args )
		{
			var (code, output, error) = Run( args );
			if ( code != 0 ) Assert.Fail( $"git {string.Join( ' ', args )} failed: {error}" );
			return output;
		}

		public (int ExitCode, string Output, string Error) Run( params string[] args )
		{
			var start = new ProcessStartInfo( "git" ) { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
			start.Environment["GIT_CONFIG_GLOBAL"] = System.IO.Path.Combine( Root, ".no-global-config" );
			start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
			start.Environment["GIT_EDITOR"] = "true";
			foreach ( var arg in args ) start.ArgumentList.Add( arg );

			try
			{
				using var process = Process.Start( start );
				var output = process.StandardOutput.ReadToEndAsync();
				var error = process.StandardError.ReadToEndAsync();
				if ( !process.WaitForExit( TimeSpan.FromMinutes( 1 ) ) )
				{
					process.Kill( true );
					Assert.Fail( $"git {string.Join( ' ', args )} timed out" );
				}
				return (process.ExitCode, output.Result, error.Result);
			}
			catch ( System.ComponentModel.Win32Exception )
			{
				return (-1, "", "git isn't available");
			}
		}

		public void Dispose()
		{
			foreach ( var file in Directory.EnumerateFiles( Root, "*", SearchOption.AllDirectories ) ) File.SetAttributes( file, FileAttributes.Normal );
			Directory.Delete( Root, true );
		}
	}
}

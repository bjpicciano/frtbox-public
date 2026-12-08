using System.CommandLine;
using System.CommandLine.Invocation;
using static Facepunch.Constants;

namespace Facepunch.Frtbox;

internal static class FrtboxCommands
{
	public static void Register( RootCommand rootCommand )
	{
		rootCommand.Description = "frtbox-build - Build tool for f&rtbox\n\nRun this from the repository root.";
		Describe( rootCommand, "bootstrap", "Set up a checkout for development: generate bindings, stage the native libraries, build the managed engine" );
		Describe( rootCommand, "build-addons", "Build the addons" );

		var resolve = new Command( "resolve-removed", "In a merge, rebase or cherry-pick that stopped on conflicts, resolve the modify/delete ones on the upstream paths this repo removes by deleting them, and those on paths it replaces to ours (upstream itself comes in by merging strip-upstream's commit)" );
		resolve.SetHandler( () => { Environment.ExitCode = (int)new Facepunch.Steps.ResolveRemoved().Run(); } );
		rootCommand.Add( resolve );

		var stripRef = new Argument<string>( "upstream", () => "upstream/master", "The upstream ref an update takes" );
		var strip = new Command( "strip-upstream", "Make the commit an upstream update is merged from: the ref's tree less the paths we remove or replace (and where upstream moved a replaced one), with upstream's commit as its parent" );
		strip.AddArgument( stripRef );
		strip.SetHandler( ( string upstream ) => { Environment.ExitCode = (int)StripUpstream.Run( upstream ); }, stripRef );
		rootCommand.Add( strip );

		var linuxOut = new Option<string>( "--out", description: "Copy the game folder less its Windows binaries, with the server, to this folder", getDefaultValue: () => null );
		var linuxServer = new Command( "linux-server", "Lay the linux-x64 dedicated server beside a finished build in game/ (launcher, .NET runtime, native libraries), on Windows or Linux" );
		linuxServer.AddOption( linuxOut );
		linuxServer.SetHandler( ( string output ) => { Environment.ExitCode = (int)LinuxServer.Run( output ); }, linuxOut );
		rootCommand.Add( linuxServer );

		var updateList = new Option<bool>( "--update-list", description: $"Record the differences there are now in {UpstreamDiff.ListPath}", getDefaultValue: () => false );
		var upstreamDiff = new Command( "upstream-diff", $"Compare the upstream files this tree changes, and their added and removed line counts, against strip-upstream's newest commit, with {UpstreamDiff.ListPath}, and check RemovedUpstreamPaths names each one it deletes" );
		upstreamDiff.AddOption( updateList );
		upstreamDiff.SetHandler( ( bool update ) => { Environment.ExitCode = (int)UpstreamDiff.Run( update ); }, updateList );
		rootCommand.Add( upstreamDiff );

		AddCheckCommand( rootCommand );

		// The client's version line reads game/.version, which upstream's build doesn't write by default
		var build = rootCommand.Subcommands.FirstOrDefault( x => x.Name == "build" );
		if ( build?.Options.FirstOrDefault( x => x.Name == "write-version" ) is Option<bool> writeVersion && build.Handler is { } inner )
		{
			writeVersion.Description += " (the default here; --write-version false to skip)";
			build.Handler = new Before( inner, context => context.ParseResult.FindResultFor( writeVersion ) is not null ? ExitCode.Success : new Facepunch.Steps.WriteVersion().Run() );
		}
	}

	static void Describe( RootCommand rootCommand, string name, string description )
	{
		if ( rootCommand.Subcommands.FirstOrDefault( x => x.Name == name ) is { } command ) command.Description = description;
	}

	static void AddCheckCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "check", "The gate before integrating: the upstream files we differ in against their list, build, the audit (no violation allowed), the hard-rule tests, the tiers that need no engine and a frame on Lavapipe, one line each and a verdict" );
		var noBuild = new Option<bool>( "--no-build", description: "Use the build that is there", getDefaultValue: () => false );
		cmd.AddOption( noBuild );
		cmd.SetHandler( ( bool skipBuild ) => { Environment.ExitCode = (int)new FrtboxCheck( skipBuild ).Run(); }, noBuild );
		rootCommand.Add( cmd );
	}

	sealed class Before( ICommandHandler inner, Func<InvocationContext, ExitCode> step ) : ICommandHandler
	{
		public int Invoke( InvocationContext context )
		{
			if ( step( context ) == ExitCode.Success ) return inner.Invoke( context );
			Environment.ExitCode = (int)ExitCode.Failure;
			return Environment.ExitCode;
		}

		public Task<int> InvokeAsync( InvocationContext context ) => Task.FromResult( Invoke( context ) );
	}

	public static void AddTestCommand( RootCommand rootCommand )
	{
		var cmd = new Command( "test", "Run the test projects of engine/Sandbox-Engine.slnx (and the addons' once built), the engine suites and end-to-end projects judged by engine/Tests/ExpectedFailures" );
		var noBuild = new Option<bool>( "--no-build", description: "Skip building before running tests (assumes projects are already built)", getDefaultValue: () => false );
		var filter = new Option<string>( "--filter", description: "dotnet test filter expression, e.g. TestCategory=HardRule", getDefaultValue: () => null );
		var managedOnly = new Option<bool>( "--managed-only", description: "Run only the projects that need no engine and start no client or editor", getDefaultValue: () => false );
		var updateExpected = new Option<bool>( "--update-expected", description: "Remove the expected-failure lines of listed tests that passed or no longer exist (an unfiltered run whose test hosts completed)", getDefaultValue: () => false );
		var project = new Option<string[]>( "--project", description: "Run only these test projects, repeatable", getDefaultValue: () => [] );
		foreach ( var option in new Option[] { noBuild, filter, managedOnly, updateExpected, project } ) cmd.AddOption( option );
		cmd.SetHandler( ( bool skipBuild, string testFilter, bool managed, bool update, string[] projects ) =>
		{
			Environment.ExitCode = (int)new FrtboxTest( skipBuild, testFilter, managed, update, projects ).Run();
		}, noBuild, filter, managedOnly, updateExpected, project );
		rootCommand.Add( cmd );
	}
}

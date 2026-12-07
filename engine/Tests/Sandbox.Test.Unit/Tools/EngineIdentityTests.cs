using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Tools;

[TestClass, TestCategory( "HardRule" )]
public class EngineIdentityTests
{
	static readonly string Root = Path.Combine( Path.GetTempPath(), "engine-identity-tests" );

	static string At( params string[] parts ) => Path.Combine( [Root, .. parts] );

	static readonly Func<string, string> Off = name => name == "FRTBOX_NO_USER_STATE" ? "1" : null;
	static readonly Func<string, string> Automated = name => name == "FRTBOX_EDITOR_AUTOMATION" ? "1" : null;
	static readonly Func<string, string> On = _ => null;

	[TestMethod]
	public void EngineLocationNeverReadsTheUpstreamVariable()
	{
		var asked = new List<string>();
		string Recording( string name, EnvironmentVariableTarget target )
		{
			asked.Add( $"{name}@{target}" );
			return null;
		}

		var nowhere = At( "elsewhere", "bin" );
		Frtbox.EngineLocation.Find( Recording, nowhere, _ => false );
		Frtbox.EngineLocation.Adopt( Recording, nowhere, _ => false, ( _, _ ) => { } );
		Assert.IsTrue( asked.Count > 0 );
		Assert.IsFalse( asked.Any( x => x.StartsWith( "FACEPUNCH_ENGINE" ) ), string.Join( ", ", asked ) );
	}

	[TestMethod]
	public void SbprojDefaultIsNeverTakenFromSbox()
	{
		var game = At( "frtbox-public", "game" );
		var sbox = Path.Combine( At( "Steam", "steamapps", "common", "sbox" ), "sbox-dev.exe" );
		var theirs = new Dictionary<string, string> { ["Sandbox.ProjectFile"] = $"\"{sbox}\" -project \"%1\"" };
		var throughVariable = new Dictionary<string, string> { ["Sandbox.ProjectFile"] = "\"%FACEPUNCH_ENGINE%\\sbox-dev.exe\" -project \"%1\"" };

		Assert.IsTrue( Frtbox.ShellIntegration.MayClaim( null, _ => null, game, _ => false ) );
		Assert.IsFalse( Frtbox.ShellIntegration.MayClaim( "Sandbox.ProjectFile", x => theirs.GetValueOrDefault( x ), game, x => x == sbox ) );
		Assert.IsFalse( Frtbox.ShellIntegration.MayClaim( "Sandbox.ProjectFile", x => theirs.GetValueOrDefault( x ), game, _ => false ) );
		Assert.IsFalse( Frtbox.ShellIntegration.MayClaim( "Sandbox.ProjectFile", x => throughVariable.GetValueOrDefault( x ), game, _ => true ) );
	}

	[TestMethod]
	public void UserStateWritersHonourTheSwitches()
	{
		var log = new List<string>();
		Assert.IsTrue( Frtbox.UserState.Allows( "test write a", log.Add, On ) );
		Assert.IsFalse( Frtbox.UserState.Allows( "test write b", log.Add, Off ) );
		Assert.IsFalse( Frtbox.UserState.Allows( "test write c", log.Add, Automated ) );
		Assert.AreEqual( Path.Combine( Path.GetTempPath(), "frtbox", "profiles" ), Frtbox.UserState.DataFolder( "profiles", null, environment: Off ) );

		foreach ( var off in new[] { Off, Automated } )
		{
			Assert.IsFalse( Frtbox.ShellIntegration.MayAssociate( off ) );
			Assert.IsFalse( Frtbox.ShellIntegration.MayUpdateJumpList( off ) );
		}

		var game = At( "frtbox-public", "game" );
		CollectionAssert.AreEqual( new[] { $"FRTBOX_ENGINE={game}" }, UpdateUserVariables( On, new(), game ) );
		CollectionAssert.AreEqual( Array.Empty<string>(), UpdateUserVariables( Off, new(), game ) );
	}

	static List<string> UpdateUserVariables( Func<string, string> process, Dictionary<string, string> user, string gamePath, List<string> read = null )
	{
		var writes = new List<string>();
		Frtbox.EngineVariable.Update( gamePath, process, x => { read?.Add( x ); return user.GetValueOrDefault( x ); }, ( name, value ) => writes.Add( $"{name}={value}" ), _ => { } );
		return writes;
	}

	[TestMethod]
	public void LaunchersLeaveTheUpstreamVariableAlone()
	{
		var game = At( "frtbox-public", "game" );
		foreach ( var upstream in new[] { null, game, At( "Steam", "steamapps", "common", "sbox" ) } )
		{
			foreach ( var process in new[] { On, Off } )
			{
				var read = new List<string>();
				var writes = UpdateUserVariables( process, new() { ["FACEPUNCH_ENGINE"] = upstream }, game, read );
				Assert.IsFalse( writes.Any( x => x.StartsWith( "FACEPUNCH_ENGINE" ) ), string.Join( ", ", writes ) );
				Assert.IsFalse( read.Contains( "FACEPUNCH_ENGINE" ), string.Join( ", ", read ) );
			}
		}
	}
}

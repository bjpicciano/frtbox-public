using Frtbox.Backend;
using Frtbox.Backend.Core;
using System;
using System.Collections.Generic;

namespace EngineTests;

// The tests swap the process's message box for a fake, so they run one at a time
[TestClass, DoNotParallelize]
public class MessageBoxTests
{
	static Func<string, string> Environment( params (string Name, string Value)[] set )
	{
		var values = new Dictionary<string, string>();
		foreach ( var (name, value) in set ) values[name] = value;
		return name => values.GetValueOrDefault( name );
	}

	static readonly Func<string, string> Clean = Environment();

	[TestMethod]
	public void NobodyIsThereForARunOfOursOrAHostWithoutAPerson()
	{
		static bool There( Func<string, string> environment = null, HostMode mode = HostMode.Client, bool dedicated = false, bool interactive = true )
			=> Platform.PersonThere( environment ?? Clean, mode, dedicated, interactive );

		Assert.IsFalse( There( Environment( ("FRTBOX_NO_USER_STATE", "1") ) ) );
		Assert.IsFalse( There( Environment( ("FRTBOX_EDITOR_AUTOMATION", "1") ), HostMode.Editor ) );
		Assert.IsFalse( There( Environment( ("FRTBOX_WINDOW", "offscreen") ) ) );
		Assert.IsFalse( There( interactive: false ) );
		Assert.IsFalse( There( dedicated: true ) );
		Assert.IsFalse( There( mode: HostMode.Server ) );
		Assert.IsFalse( There( mode: HostMode.Tool ) );
		Assert.IsFalse( There( mode: HostMode.Test ) );
		Assert.IsFalse( There( mode: HostMode.Client | HostMode.Test ) );
	}

	[TestMethod]
	public void ATestHostOnlyLogsTheBox()
	{
		var shown = new List<string>();
		var before = Platform.Show;
		Platform.Show = ( title, message ) => shown.Add( $"{title}: {message}" );
		try
		{
			Platform.MessageBox( "Unable to Start Game", "No graphics device that can run the game was found." );
			Platform.MessageBox( "Couldn't open project", "Couldn't open project file: nowhere.sbproj", Clean );
		}
		finally
		{
			Platform.Show = before;
		}

		Assert.AreEqual( 0, shown.Count, string.Join( "\n", shown ) );
	}
}

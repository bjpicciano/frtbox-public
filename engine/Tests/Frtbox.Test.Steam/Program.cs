global using Microsoft.VisualStudio.TestTools.UnitTesting;
global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Threading.Tasks;
global using Assert = Microsoft.VisualStudio.TestTools.UnitTesting.Assert;

namespace Frtbox.Test.Steam;

// The test host loads this assembly as a library; run as a program it is a peer process
public static class Program
{
	public static int Main( string[] args ) => Peer.Run( args );
}

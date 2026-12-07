#nullable disable
using System;
using System.Runtime.CompilerServices;

static class TestTempSetup
{
	static TestTemp.Run run;

#pragma warning disable CA2255 // A test assembly is only ever loaded by its test host, which is what this is for
	[ModuleInitializer]
	internal static void Begin()
#pragma warning restore CA2255
	{
		run = TestTemp.Begin();
		if ( run is not null ) AppDomain.CurrentDomain.ProcessExit += ( _, _ ) => run.Dispose();
	}
}

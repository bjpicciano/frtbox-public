using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frtbox.QtGlue.ToolsTest;

[TestClass]
public class ToolsExchangeTests
{
	[TestMethod]
	public unsafe void SandboxToolsCompletesTheExchange()
	{
		ToolsHost.RequireLibrary();

		Assert.IsTrue( (bool)typeof( Managed.SourceTools.NativeInterop ).GetField( "_initialized", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic ).GetValue( null ), "NativeInterop didn't finish" );
		Assert.AreEqual( ToolsHost.ManagedSlots, ToolsHost.Export<int>( "frtbox_tools_slot_count" ) );
		Console.WriteLine( $"Sandbox.Tools exchanged {ToolsHost.ManagedSlots} slots with {ToolsHost.LibraryPath} (hash {ToolsHost.ManagedHash})" );

		Assert.AreEqual( Environment.GetEnvironmentVariable( "QT_QPA_PLATFORM" ), Marshal.PtrToStringUTF8( ToolsHost.Export<IntPtr>( "frtbox_qtglue_test_platform_name" ) ) );

		var overrideSlot = (delegate* unmanaged<int, IntPtr, int>)ToolsHost.ExportAddress( "frtbox_tools_override_slot" );
		Assert.AreEqual( 1, overrideSlot( 0, IntPtr.Zero ), "slot 0" );
		Assert.AreEqual( 2, overrideSlot( ToolsHost.ManagedSlots, IntPtr.Zero ), "out of range" );
		Assert.AreEqual( 3, overrideSlot( 1, IntPtr.Zero ), "after the exchange" );
	}

	[TestMethod]
	public void CrashDialogsAreOffFromLoad()
	{
		ToolsHost.RequireLibrary();
		if ( !OperatingSystem.IsWindows() ) Assert.Inconclusive( "Windows error modes only" );

		const uint SEM_FAILCRITICALERRORS = 0x1, SEM_NOGPFAULTERRORBOX = 0x2;
		uint mode = GetErrorMode();
		Assert.AreEqual( SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX, mode & ( SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX ), $"error mode {mode:X}" );
	}

	[DllImport( "kernel32.dll" )] static extern uint GetErrorMode();
}

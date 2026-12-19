namespace Frtbox;

// The device's own notes (frame stalls, the Vulkan loader on installed layers) are engine diagnostics; its errors, and everything validation asked for, stay in the console
internal static class DeviceNotes
{
	static readonly Sandbox.Diagnostics.Logger log = new( "Graphics" );

	internal static void Log( Borealis.Vulkan.DeviceMessage m )
	{
		if ( m.Severity >= Borealis.Vulkan.MessageSeverity.Error ) log.Error( $"Borealis.Vulkan: {m.Text}" );
		else EngineDiagnostics.Info( log, $"Borealis.Vulkan: {m.Severity} {m.Text}" );
	}
}

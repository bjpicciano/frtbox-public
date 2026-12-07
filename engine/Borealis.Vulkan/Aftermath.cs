namespace Borealis.Vulkan;

/// <summary>
/// Spike: NVIDIA Aftermath left out. The device keeps its optional crash-dump hook; this never makes one, so no Aftermath
/// library is looked for or loaded.
/// </summary>
internal sealed class Aftermath
{
	Aftermath() { }

	public static Aftermath ForProcess( uint vendorId, string dumpFolder, string applicationName, bool keepSpirv, out string why )
	{
		why = "left out of this build";
		return null;
	}

	public void AddShader( ReadOnlySpan<byte> spirv, string name ) { }

	public void WaitForCrashDump() { }

	public List<string> CrashShaderNames() => [];

	public List<string> WrittenDumps() => [];
}

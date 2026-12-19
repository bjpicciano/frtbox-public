using static Editor.StandaloneExporter;

namespace Editor;

public partial class StandaloneExporter
{
	public enum BuildStep
	{
		Unknown,
		CopyDLLs,
		CopyCoreAssets,
		CopyBaseAssets,
		CopyCloudAssets,
		CopyProjectAssets,
		CopyCode,
		CopyMisc,
		FinalizeExecutable,
		CopyRuntime
	}
}

public static class BuildStepExtensions
{
	public static string GetDescription( this BuildStep step ) => step switch
	{
		BuildStep.CopyDLLs => "Copying core f&rtbox DLL files",
		BuildStep.CopyCode => "Copying core f&rtbox code files",
		BuildStep.CopyCoreAssets => "Copying core f&rtbox assets",
		BuildStep.CopyBaseAssets => "Copying base f&rtbox assets",
		BuildStep.CopyCloudAssets => "Copying project cloud assets",
		BuildStep.CopyProjectAssets => "Copying project local assets",
		BuildStep.FinalizeExecutable => "Finalizing standalone executable",
		BuildStep.CopyRuntime => "Copying the .NET runtime",
		_ => "Copying miscallaneous files",
	};
}

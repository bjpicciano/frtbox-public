namespace Sandbox.Engine.Shaders;

// Projects' editor code runs mat_reloadshaders after a compile; the renderer already takes each compile as it finishes, so the command only has to be known.
internal static class ShaderReloadCommand
{
	[ConCmd( "mat_reloadshaders", Help = "Reload a shader after it compiled (the renderer takes each compile as it finishes)" )]
	internal static void Reload( string path = null )
	{
	}
}

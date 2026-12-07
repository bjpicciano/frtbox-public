using System;

namespace Editor.CodeEditors;

[Title( "Visual Studio" )]
public class VisualStudio : ICodeEditor
{
	public void OpenFile( string path, int? line, int? column )
	{
		var sln = CodeEditor.FindSolutionFromPath( System.IO.Path.GetDirectoryName( path ) );
		Launch( $"\"{sln}\" \"{path}\" \"{line ?? 1}\"", $"/edit \"{path}\" /command \"Edit.GoTo {line ?? 1}\"" ); // TODO: vsopen doesn't do column but it's an easy add
	}

	public void OpenSolution()
	{
		var sln = $"\"{CodeEditor.AddonSolutionPath()}\"";
		Launch( sln, sln );
	}

	public void OpenAddon( Project addon )
	{
		OpenSolution();
	}

	public bool IsInstalled() => !string.IsNullOrEmpty( FindVisualStudio() );

	/// <summary>
	/// Uses vsopen to open the file in a currently running instance of Visual Studio.
	/// Failing that it will launch it.
	/// </summary>
	private static void Launch( string arguments, string devenvArguments )
	{
		// vsopen isn't shipped here (it was a binary of upstream's bin): without it Visual Studio itself opens what it's given
		var vsopen = $"{Environment.CurrentDirectory}/bin/win64/vsopen.exe";
		if ( System.IO.File.Exists( vsopen ) )
			CodeEditorLocator.Launch( vsopen, $"\"{FindVisualStudio()}\" {arguments}" );
		else
			CodeEditorLocator.Launch( FindVisualStudio(), devenvArguments );
	}

	internal static string[] VsWhereCandidates =
	[
		$"{Environment.CurrentDirectory}/bin/win64/vswhere.exe",
		"%ProgramFiles(x86)%/Microsoft Visual Studio/Installer/vswhere.exe",
	];

	static string VisualStudioPath;

	/// <summary>
	/// Uses vswhere (https://github.com/microsoft/vswhere) to find where Visual Studio is installed.
	/// This will return the most latest version, as well as one with .NET SDK installed.
	/// </summary>
	/// <returns>The full installation path of devenv.exe, or null when there isn't one.</returns>
	static string FindVisualStudio()
	{
		// Windows only: vswhere and Visual Studio are
		if ( !OperatingSystem.IsWindows() )
			return null;

		if ( VisualStudioPath != null )
		{
			return VisualStudioPath;
		}

		// Always use the same one that's already open
		foreach ( var p in System.Diagnostics.Process.GetProcessesByName( "devenv" ) )
		{
			VisualStudioPath = p.MainModule.FileName;
			return VisualStudioPath;
		}

		// Otherwise use vswhere to find the latest one with .NET installed (prerelease is valid too)
		var vswhere = CodeEditorLocator.Find( VsWhereCandidates );
		if ( vswhere is null )
		{
			VisualStudioPath = "";
			return VisualStudioPath;
		}

		var startInfo = new System.Diagnostics.ProcessStartInfo
		{
			CreateNoWindow = true,
			Arguments = "-latest -prerelease -requires Microsoft.NetCore.Component.SDK -property productPath",
			FileName = vswhere,
			RedirectStandardOutput = true
		};

		var process = System.Diagnostics.Process.Start( startInfo );
		VisualStudioPath = process.StandardOutput.ReadToEnd().Trim();
		return VisualStudioPath;
	}
}

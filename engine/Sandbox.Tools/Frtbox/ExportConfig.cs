namespace Editor;

public partial class ExportConfig
{
	/// <summary>
	/// Ship the game's mesh files as they are, beside what the export imported from them. Off, the export ships only the
	/// imported data for them, so the game's source meshes aren't in it. Images always ship: materials are made from them.
	/// </summary>
	[Title( "Include Source Art" )]
	public bool IncludeSourceArt { get; set; }

	/// <summary>
	/// Export the game's dedicated server instead of the game: the executable runs the game headless as a dedicated server
	/// (engine/Launcher/SboxStandaloneServer), and the folder carries nothing only drawing needs (its compiled shaders, SDL3).
	/// </summary>
	[Title( "Dedicated Server" )]
	public bool DedicatedServer { get; set; }

	/// <summary>
	/// The player can pause, quit and open the settings (display, graphics, audio, controls, key binds, game) from a pause menu on Escape. Off, Escape is the game's alone.
	/// </summary>
	[Title( "Pause Menu and Settings" )]
	public bool PauseMenu { get; set; } = true;

	/// <summary>
	/// The player can open the developer console and the dev tools, as in a dev client. Off, no key or command a player has opens either.
	/// </summary>
	[Title( "Developer Console and Tools" )]
	public bool DeveloperConsole { get; set; }
}

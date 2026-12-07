namespace Frtbox;

// f&rtbox mounts no other games' content: the mount host is made and stays empty. Tests of the host itself may turn it on.
internal static class GameMounts
{
	internal static bool Inert { get; set; } = true;
}

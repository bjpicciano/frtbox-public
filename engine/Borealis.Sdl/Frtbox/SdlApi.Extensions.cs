namespace Borealis.Sdl;

internal static partial class SdlApi
{
	// sdl_support's calls from someone else (f&rtbox's SDL backend, which makes them its own way): what it answers for a name is used, and sdl_support isn't loaded for it
	internal static Func<string, nint> ExtensionOverride;
}

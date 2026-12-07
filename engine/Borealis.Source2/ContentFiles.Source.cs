namespace Borealis.Source2;

#pragma warning disable CS1591

public sealed partial class ContentFiles
{
	IContentSource source;

	public IContentSource Source { get => source ?? DefaultSource; set => source = value; }

	public static IContentSource DefaultSource { get; set; }
}

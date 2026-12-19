using Borealis.Content;
using Borealis.Source2;

// In the namespace every Borealis project's code is inside, so code there that has a ContentFiles finds its Source with no using added
namespace Borealis;

#pragma warning disable CS1591

// Where the renderer's content comes from in place of compiled files: one source for every ContentFiles
public static class ContentSource
{
	public static IContentSource Default { get; set; }

	extension( ContentFiles content )
	{
		public IContentSource Source => Default;

		public static IContentSource DefaultSource { get => Default; set => Default = value; }
	}
}

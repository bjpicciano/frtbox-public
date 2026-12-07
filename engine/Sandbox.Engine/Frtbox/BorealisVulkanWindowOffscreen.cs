namespace Sandbox;

internal sealed partial class BorealisVulkanWindow
{
	// A window with no surface, for an editor view with no native window (Qt's offscreen platform): Presented says a frame is in Target
	public static BorealisVulkanWindow Offscreen( BorealisVulkanRenderBackend backend, Vector2 pixelSize ) => new( backend, pixelSize );

	BorealisVulkanWindow( BorealisVulkanRenderBackend backend, Vector2 pixelSize )
	{
		this.backend = backend;
		IsOffscreen = true;
		Size = pixelSize;
		timestamps = CreateTimestamps( backend, out timestampMs );
		lock ( Live ) Live.Add( this );
	}

	public bool IsOffscreen { get; }

	public Action<BorealisVulkanWindow> Presented { get; set; }

	// Read by reflection from outside the repo, to tell that frames reach the screen
	public ulong PresentCount { get; private set; }
}

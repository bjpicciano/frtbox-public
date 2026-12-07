namespace Borealis.Backend;

public sealed partial class BackendDevice
{
	/// <summary>
	/// The target of a view left to finish with its parent (a deferred child), which <see cref="MakeReadable"/> makes readable
	/// once the view is submitted, before the parent's lists: until then the parent's draws that sample it bind it as readable
	/// rather than the default texture, though they're recorded while it's still a target.
	/// </summary>
	public void MakeReadableLater( GpuTexture texture )
	{
		if ( texture is BackendTexture t ) t.ReadableWhenSampled = true;
	}
}

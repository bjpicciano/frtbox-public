namespace Editor;

public class WrappedAssetBrowser : Widget
{
	public LocalAssetBrowser Local { get; private set; }

	private VerticalTabWidget Tabs;

	public WrappedAssetBrowser( Widget parent, List<AssetType> assetTypeFilters ) : base( parent )
	{
		MinimumSize = new( 100, 100 );

		Layout = Layout.Row();

		Local = new LocalAssetBrowser( this, assetTypeFilters );

		// Upstream's second tab browsed other installed games' content (mounts), which f&rtbox doesn't read
		Tabs = Layout.Add( new VerticalTabWidget( this ) );
		Tabs.AddPage( "Local", "folder", Local, "Local" );
	}

	public AssetBrowser GetBrowser( string path ) => Local;

	public AssetBrowser GetBrowser( Asset asset ) => GetBrowser( asset.Path );
	public AssetBrowser GetBrowser( AssetEntry asset ) => GetBrowser( asset.AbsolutePath );

	public void SwitchTo( Widget widget ) => Tabs.SetPage( widget );
}

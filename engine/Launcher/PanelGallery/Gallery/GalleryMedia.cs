namespace Sandbox.PanelGallery;

// Made here rather than fetched, so the gallery needs no network.
public static class GalleryMedia
{
	static string photo;

	public static string Photo => photo ??= MakePhoto();

	static string MakePhoto()
	{
		using var bitmap = new Bitmap( 320, 200 );

		var sky = new Gradient( new Gradient.ColorFrame( 0, new Color( 0.18f, 0.32f, 0.62f ) ), new Gradient.ColorFrame( 1, new Color( 0.95f, 0.66f, 0.42f ) ) );
		bitmap.SetLinearGradient( new Vector2( 0, 0 ), new Vector2( 0, 140 ), sky );
		bitmap.DrawRect( 0, 0, 320, 140 );

		bitmap.SetFill( new Color( 1f, 0.9f, 0.6f ) );
		bitmap.DrawCircle( 230, 70, 26 );

		bitmap.SetFill( new Color( 0.22f, 0.42f, 0.24f ) );
		bitmap.DrawCircle( 70, 210, 110 );
		bitmap.SetFill( new Color( 0.15f, 0.33f, 0.2f ) );
		bitmap.DrawCircle( 250, 230, 120 );

		return "data:image/png;base64," + Convert.ToBase64String( bitmap.ToPng() );
	}
}

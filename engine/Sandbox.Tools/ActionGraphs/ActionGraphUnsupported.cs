using System;
using Facepunch.ActionGraphs;
using Frtbox.ActionGraphs;

namespace Editor.ActionGraphs;

// The graph editor needs Facepunch's proprietary runtime, so its .sbproj leaves it out (see ActionGraphEditorUnavailable.cs there); these stand in for its entry points.

internal static class ActionGraphAssetOpener
{
	[EditorForAssetType( "action" )]
	public static void Open( Asset asset )
	{
		ActionGraphSupport.ReportEditorUnavailable( asset.Path );
	}
}

[CustomEditor( typeof( Delegate ) ), CustomEditor( typeof( ActionGraph ) ), CustomEditor( typeof( IActionGraphDelegate ) )]
public sealed class UnsupportedActionGraphControlWidget : ControlWidget
{
	public override bool IsControlButton => true;

	public UnsupportedActionGraphControlWidget( SerializedProperty property ) : base( property )
	{
		HorizontalSizeMode = SizeMode.CanGrow | SizeMode.Expand;
		Cursor = CursorShape.Finger;
		MouseTracking = true;
	}

	private IReadOnlyList<ActionGraph> Graphs => SerializedProperty.GetValue<object>( null ) switch
	{
		ActionGraph graph => [graph],
		IActionGraphDelegate graphDelegate => [graphDelegate.Graph],
		Delegate deleg => deleg.GetActionGraphs().ToArray(),
		_ => []
	};

	protected override void PaintControl()
	{
		var rect = new Rect( 0, Size ).Shrink( 8, 0, 0, 0 );

		string text;
		if ( SerializedProperty.IsMultipleDifferentValues ) text = "Multiple Values";
		else if ( Graphs.Count == 0 ) text = "None";
		else text = Graphs.Count == 1 ? "Action Graph (not supported)" : $"{Graphs.Count} Action Graphs (not supported)";

		Paint.SetDefaultFont();
		Paint.SetPen( Theme.TextControl.WithAlpha( 0.6f ) );
		Paint.DrawText( rect, text, TextFlag.LeftCenter );
	}

	protected override void OnMouseClick( MouseEvent e )
	{
		base.OnMouseClick( e );

		var location = Graphs.Select( x => x.SourceLocation?.ToString() ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) );

		ActionGraphSupport.ReportEditorUnavailable( location is null
			? $"'{SerializedProperty.DisplayName}'"
			: $"'{SerializedProperty.DisplayName}' in {location}" );
	}
}

using System;
using System.Runtime.InteropServices;
using Editor;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sandbox;

[assembly: DoNotParallelize]

namespace Frtbox.QtGlue.ToolsTest;

[TestClass]
public class RealWidgetTests
{
	const int MouseButtonPress = 2, MouseButtonRelease = 3;
	const int LeftButton = 1, RightButton = 2;

	[TestInitialize]
	public void Require() => ToolsHost.RequireLibrary();

	static unsafe int SendMouse( IntPtr widget, int type, double x, double y, int button, int buttons )
		=> ((delegate* unmanaged< IntPtr, int, double, double, int, int, int, int >)ToolsHost.ExportAddress( "frtbox_qtglue_test_send_mouse" ))( widget, type, x, y, button, buttons, 0 );

	static void Click( Widget w, int button, double x = 20, double y = 20 )
	{
		SendMouse( w._widget, MouseButtonPress, x, y, button, button );
		SendMouse( w._widget, MouseButtonRelease, x, y, button, 0 );
	}

	class ClickCounter : Widget
	{
		public int Clicks, RightClicks, Presses;

		public ClickCounter( Widget parent = null ) : base( parent ) { }

		protected override void OnMousePress( MouseEvent e )
		{
			Presses++;
			base.OnMousePress( e );
		}

		protected override void OnMouseClick( MouseEvent e )
		{
			Clicks++;
			base.OnMouseClick( e );
		}

		protected override void OnMouseRightClick( MouseEvent e )
		{
			RightClicks++;
			base.OnMouseRightClick( e );
		}
	}

	[TestMethod]
	public void ClicksReachTheRealWidget()
	{
		int actionClicks = 0, applicationClicks = 0;
		Action<Widget, MouseEvent> onClicked = ( _, _ ) => applicationClicks++;
		ClickCounter w = null;

		try
		{
			Editor.Application.OnWidgetClicked += onClicked;

			ToolsHost.Invoke( () =>
			{
				w = new ClickCounter();
				w.MouseClick += () => actionClicks++;
				w.Size = new Vector2( 80, 40 );
				Click( w, LeftButton );
				Click( w, RightButton );
			} );
		}
		finally
		{
			Editor.Application.OnWidgetClicked -= onClicked;
		}

		Assert.AreEqual( 2, w.Presses );
		Assert.AreEqual( 1, w.Clicks, "OnMouseClick" );
		Assert.AreEqual( 1, actionClicks, "MouseClick" );
		Assert.AreEqual( 1, applicationClicks, "Editor.Application.OnWidgetClicked" );
		Assert.AreEqual( 1, w.RightClicks, "OnMouseRightClick" );

		ToolsHost.Invoke( () => w.Destroy() );
	}
}

// Format: "@body Class::Function" (or "Class::Function/argcount" for one overload) ... "@end".
// Inside a body the parameters are already native, under their declared names, and `self` is the instance.

// The def started the closed tool framework's frame timer.
@body qApp::SetHeartbeat
	frtbox::SetHeartbeat( enabled );
@end

// The def asked the OS for the foreground window inline; that lives in the platform file now.
@body qApp::IsApplicationActive
	auto *window = qApp->activeWindow();
	if ( qApp->applicationState() != Qt::ApplicationActive || !window || !window->isVisible() || window->isMinimized() )
		return false;

	// The offscreen platform has no OS windows: Qt's own activation is the whole answer there
	if ( QGuiApplication::platformName() == QLatin1String( "offscreen" ) ) return true;
	return frtbox::platform::IsForegroundWindow( window );
@end

// QApplication::desktop() is gone in Qt 6.
@body qApp::DpiPixelRatio
	return (float)qApp->devicePixelRatio();
@end

// The def built argv from the engine command line and set Qt 5's high-DPI attributes.
@body qApp::Initialize
	frtbox::InitializeApplication();
@end

// The managed side sets every sheet itself, so re-polishing is all that is left.
@body qApp::ReloadTabbedStyle
	for ( QWidget* w : QApplication::topLevelWidgets() )
		frtbox::Repolish( w );
@end

// Ends the process at once, like the engine's Plat_ExitProcess: no static destructors, no runtime shutdown.
@body qApp::exit
	std::_Exit( 0 );
@end

// QApplication::desktop()->winId() named the whole desktop; Qt 6 uses window id 0 for that.
@body QScreen::getCapture
	QRect screenRect = self->geometry();
	QPixmap capture = self->grabWindow( 0, 0, 0, screenRect.width(), screenRect.height() );
	return new QPixmap( capture );
@end

// In automation the cursor is never the OS's.
@body qApp::CursorPosition
	return frtbox::CursorPos();
@end

@body qApp::SetCursorPosition
	frtbox::WarpCursor( QPointF( pos ) );
@end

// isTopLevel() was removed in Qt 6.
@body QWidget::isTopLevel
	return self->isWindow();
@end

// AddClassName is no Qt API; the editor's stylesheets use the names as type selectors.
@body QWidget::AddClassName
	frtbox::AddClassName( self, name );
@end

@body QWidget::Polish
	frtbox::Repolish( self );
@end

// Qt 6 names for what the defs read through Qt 5 accessors.
@body QMouseEvent::localPos
	return self->position();
@end

@body QMouseEvent::windowPos
	return self->scenePosition();
@end

@body QMouseEvent::screenPos
	return self->globalPosition();
@end

@body QDropEvent::pos
	return self->position().toPoint();
@end

@body QDropEvent::mouseButtons
	return self->buttons();
@end

@body QDropEvent::keyboardModifiers
	return self->modifiers();
@end

// Qt 6 dropped the duration; the click always animates for 100 ms.
@body QAbstractButton::animateClick
	self->animateClick();
@end

// Balanced, so repeated calls don't stack override cursors.
@body g_pToolFramework2::SetOverrideCursor
	static bool hidden = false;
	if ( hideCursor == hidden ) return;
	hidden = hideCursor;
	if ( hidden ) QGuiApplication::setOverrideCursor( QCursor( Qt::BlankCursor ) );
	else QGuiApplication::restoreOverrideCursor();
@end

// No deferred deletes here: the blocking caller may still be using what's queued for deletion.
@body g_pToolFramework2::Spin
	if ( qApp ) QCoreApplication::processEvents();
@end

// Outside exec() Qt never runs deferred deletes by itself; last, so widgets the managed frame closed go this frame.
@body g_pToolFramework2::Tools_RunFrame
	if ( !qApp ) return;
	QCoreApplication::processEvents();
	Editor::ManagedTools::RunFrame();
	QCoreApplication::sendPostedEvents( nullptr, QEvent::DeferredDelete );
@end

// Nothing here slows the editor below the caps its user set, so there is no rate to ask back.
@body g_pToolFramework2::SetWantsFullFrameRate
	(void)frames;
@end

@body g_pBindSystemGlobalHotkeys::Cmd_DebugWidgetUnderMouse
	frtbox::LogWidgetChain( "under mouse", QApplication::widgetAt( QCursor::pos() ) );
@end

@body g_pBindSystemGlobalHotkeys::Cmd_DebugWidgetWithFocus
	frtbox::LogWidgetChain( "with focus", QApplication::focusWidget() );
@end

@body g_pBindSystemGlobalHotkeys::Cmd_DebugWidgetActiveWindow
	frtbox::LogWidgetChain( "active window", QApplication::activeWindow() );
@end

// The def made the pixmap inline; ours also finds the "/image/" names.
@body QPixmap::CreateFromFile
	return frtbox::LoadPixmap( filename );
@end

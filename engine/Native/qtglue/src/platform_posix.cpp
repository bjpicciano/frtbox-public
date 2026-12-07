#include "qtglue/classes.h"

#include <dlfcn.h>

namespace frtbox::platform
{
	bool IsForegroundWindow( QWidget* )
	{
		// Qt's own activation state is all there is to go on here.
		return true;
	}

	QPoint NativeCursorPos()
	{
		QPoint p = QCursor::pos();
		QScreen* screen = QGuiApplication::screenAt( p );
		qreal dpr = screen ? screen->devicePixelRatio() : 1.0;
		return QPoint( qRound( p.x() * dpr ), qRound( p.y() * dpr ) );
	}

	void SetNativeCursorPos( const QPoint& pos )
	{
		QScreen* screen = QGuiApplication::primaryScreen();
		qreal dpr = screen ? screen->devicePixelRatio() : 1.0;
		QCursor::setPos( QPoint( qRound( pos.x() / dpr ), qRound( pos.y() / dpr ) ) );
	}

	void SetDarkTitleBar( QWidget* )
	{
	}

	QString LibraryDirectory()
	{
		Dl_info info;
		if ( dladdr( (void*)&LibraryDirectory, &info ) == 0 || info.dli_fname == nullptr ) return QString();
		return QFileInfo( QString::fromUtf8( info.dli_fname ) ).absolutePath();
	}

	void SuppressErrorDialogs()
	{
	}

	void AllowErrorDialogs()
	{
	}

	void ImportQtEnvironment()
	{
		// setenv and getenv share one environment here.
	}

	bool InputQueued()
	{
		// Nothing here asks the window system what it holds without taking it: a click waits for the next frame
		return false;
	}

	bool IsVirtualKeyDown( int, bool& known )
	{
		// No portable way to ask the window system; CQUtils falls back to the keys Qt saw.
		known = false;
		return false;
	}

	bool HasNativeFrameless()
	{
		return false;
	}

	QString StackTrace()
	{
		return QString();
	}

	void InitFrameless( CFramelessMainWindow* )
	{
	}

	bool FramelessNativeEvent( CFramelessMainWindow*, const QByteArray&, void*, qintptr* )
	{
		return false;
	}

	// No quiet desktop here yet: automation on X11 or Wayland would show its windows
	bool BeginQuietDesktop() { return false; }
	void QuietDesktopReady() {}
	void EndQuietDesktop() {}
	bool IsQuietDesktop() { return false; }

	void QuietDesktopStats( int* refusedActivations, int* parked, void** active, void** focus )
	{
		if ( refusedActivations ) *refusedActivations = 0;
		if ( parked ) *parked = 0;
		if ( active ) *active = nullptr;
		if ( focus ) *focus = nullptr;
	}
}

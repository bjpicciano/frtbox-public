#include "qtglue/classes.h"

#include <QtGui/qpa/qwindowsysteminterface.h>
#include <QtGui/private/qhighdpiscaling_p.h>

DLL_EXPORT int CC frtbox_qtglue_test_send_mouse( QWidget* target, int type, double x, double y, int button, int buttons, int modifiers )
{
	if ( target == nullptr ) return 0;

	QPointF local( x, y );
	QPointF global = target->mapToGlobal( local );
	QMouseEvent e( (QEvent::Type)type, local, local, global, (Qt::MouseButton)button, (Qt::MouseButtons)buttons, (Qt::KeyboardModifiers)modifiers );
	QCoreApplication::sendEvent( target, &e );
	return e.isAccepted() ? 1 : 0;
}

DLL_EXPORT int CC frtbox_qtglue_test_send_key( QWidget* target, int type, int key, int modifiers, const char16_t* text )
{
	if ( target == nullptr ) return 0;

	QKeyEvent e( (QEvent::Type)type, key, (Qt::KeyboardModifiers)modifiers, text ? QString::fromUtf16( text ) : QString() );
	QCoreApplication::sendEvent( target, &e );
	return e.isAccepted() ? 1 : 0;
}

DLL_EXPORT int CC frtbox_qtglue_test_grab( QWidget* target, int* width, int* height, uint32_t* pixels, int capacity )
{
	if ( target == nullptr ) return 0;

	QImage image = target->grab().toImage().convertToFormat( QImage::Format_ARGB32 );
	*width = image.width();
	*height = image.height();

	int count = image.width() * image.height();
	if ( pixels != nullptr && capacity >= count )
	{
		for ( int y = 0; y < image.height(); y++ )
			memcpy( pixels + y * image.width(), image.constScanLine( y ), (size_t)image.width() * 4 );
	}

	return count;
}

DLL_EXPORT int CC frtbox_qtglue_test_has_native_window( QWidget* target )
{
	return target && target->testAttribute( Qt::WA_NativeWindow ) && target->internalWinId() != 0 ? 1 : 0;
}

DLL_EXPORT void* CC frtbox_qtglue_test_native_handle( QWidget* target )
{
	return target ? (void*)target->internalWinId() : nullptr;
}

DLL_EXPORT const char* CC frtbox_qtglue_test_platform_name()
{
	static QByteArray name;
	name = QGuiApplication::platformName().toUtf8();
	return name.constData();
}

DLL_EXPORT int CC frtbox_qtglue_test_send_context_menu( QWidget* target, int x, int y )
{
	if ( target == nullptr ) return 0;

	QPoint local( x, y );
	QContextMenuEvent e( QContextMenuEvent::Mouse, local, target->mapToGlobal( local ) );
	QCoreApplication::sendEvent( target, &e );
	return e.isAccepted() ? 1 : 0;
}

// As Qt itself reads it: the C runtime environment.
DLL_EXPORT const char16_t* CC frtbox_qtglue_test_qt_environment( const char* name )
{
	static QString value;
	value = qEnvironmentVariable( name );
	return reinterpret_cast<const char16_t*>( value.utf16() );
}

// In automation the cursor is the one this input carries, never the OS's.
namespace
{
	// As the OS picks it: a native child's window (WA_NativeWindow, like the 3D views) where one covers the point.
	QWindow* WindowAt( QWidget* target, QPointF local, QPointF& windowPos, QPointF& global )
	{
		if ( target == nullptr ) return nullptr;
		global = target->mapToGlobal( local );
		QWidget* top = target->window();
		QWidget* under = top->childAt( top->mapFromGlobal( global ).toPoint() );
		if ( under == nullptr ) under = top;
		QWidget* native = under->internalWinId() ? under : under->nativeParentWidget();
		if ( native == nullptr ) native = top;
		QWindow* window = native->windowHandle();
		if ( window == nullptr ) return nullptr;
		windowPos = native->mapFromGlobal( global );
		// The window system hands Qt native pixels, which Qt scales to its own: so do these.
		windowPos = QHighDpi::toNativeLocalPosition( windowPos, window );
		global = QHighDpi::toNativeGlobalPosition( global, window );
		return window;
	}

	QPointer<QWindow> g_hovered;

	void Hover( QWindow* window, QPointF windowPos, QPointF global )
	{
		if ( g_hovered == window ) return;
		QWindowSystemInterface::handleEnterLeaveEvent( window, g_hovered.data(), windowPos, global );
		QWindowSystemInterface::flushWindowSystemEvents();
		g_hovered = window;
	}
}

DLL_EXPORT int CC frtbox_qtglue_test_input_mouse( QWidget* target, int type, double x, double y, int button, int buttons, int modifiers )
{
	QPointF windowPos, global;
	QWindow* window = WindowAt( target, QPointF( x, y ), windowPos, global );
	if ( window == nullptr ) return 0;

	Hover( window, windowPos, global );

	// A click activates the top-level window it lands in, as the OS does
	QWindow* top = target->window()->windowHandle();
	QWindow* focus = QGuiApplication::focusWindow();
	if ( type == QEvent::MouseButtonPress && top && focus != top && !( focus && top->isAncestorOf( focus ) ) )
		QWindowSystemInterface::handleFocusWindowChanged<QWindowSystemInterface::SynchronousDelivery>( top, Qt::ActiveWindowFocusReason );

	QWindowSystemInterface::handleMouseEvent<QWindowSystemInterface::SynchronousDelivery>( window, windowPos, global, (Qt::MouseButtons)buttons, (Qt::MouseButton)button, (QEvent::Type)type, (Qt::KeyboardModifiers)modifiers );
	return 1;
}

// Eighths of a degree: 120 is one notch.
DLL_EXPORT int CC frtbox_qtglue_test_input_wheel( QWidget* target, double x, double y, int angleDelta, int modifiers )
{
	QPointF windowPos, global;
	QWindow* window = WindowAt( target, QPointF( x, y ), windowPos, global );
	if ( window == nullptr ) return 0;

	Hover( window, windowPos, global );
	QWindowSystemInterface::handleWheelEvent( window, windowPos, global, QPoint(), QPoint( 0, angleDelta ), (Qt::KeyboardModifiers)modifiers );
	QWindowSystemInterface::flushWindowSystemEvents();
	return 1;
}

DLL_EXPORT int CC frtbox_qtglue_test_input_key( QWidget* target, int type, int key, int modifiers, const char16_t* text )
{
	QWindow* window = target ? target->window()->windowHandle() : nullptr;
	if ( window == nullptr ) return 0;

	QWindowSystemInterface::handleKeyEvent<QWindowSystemInterface::SynchronousDelivery>( window, (QEvent::Type)type, key, (Qt::KeyboardModifiers)modifiers, text ? QString::fromUtf16( text ) : QString() );
	return 1;
}

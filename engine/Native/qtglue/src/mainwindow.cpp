#include "qtglue/classes.h"

CFramelessMainWindow::CFramelessMainWindow( QWidget* parent ) : QMainWindow( parent )
{
	setWindowFlags( windowFlags() | Qt::FramelessWindowHint | Qt::Window );

	// The border and move areas are mostly covered by child widgets, so watch every widget's events.
	if ( !frtbox::platform::HasNativeFrameless() )
		qApp->installEventFilter( this );
}

CManagedMainWindow::CManagedMainWindow( QWidget* parent, Editor::Window managed ) : ManagedWidget( managed, parent )
{
	m_darkMode = true;
}

void CFramelessMainWindow::SetTitleBarWidgets( QPushButton* icon, QLabel* titleLabel, QMenuBar* menuBar, QWidget* grabber, QWidget*, QWidget* maximizeButton, QWidget* )
{
	m_icon = icon;
	m_title = titleLabel;
	m_menuBar = menuBar;
	m_grabber = grabber;
	m_maximizeButton = maximizeButton;
}

Qt::Edges CFramelessMainWindow::EdgesAt( const QPoint& p ) const
{
	Qt::Edges edges;
	if ( isMaximized() || isFullScreen() ) return edges;

	if ( p.x() < ResizeBorder ) edges |= Qt::LeftEdge;
	if ( p.x() >= width() - ResizeBorder ) edges |= Qt::RightEdge;
	if ( p.y() < ResizeBorder ) edges |= Qt::TopEdge;
	if ( p.y() >= height() - ResizeBorder ) edges |= Qt::BottomEdge;
	return edges;
}

CFramelessMainWindow::Hit CFramelessMainWindow::HitAt( const QPoint& p ) const
{
	if ( !rect().contains( p ) ) return Hit::Client;

	// The widget actually under the point: clicks on the grabber's own children (tool buttons) are theirs.
	QWidget* w = childAt( p );
	if ( w == nullptr ) return Hit::Client;

	if ( m_maximizeButton && ( w == m_maximizeButton || m_maximizeButton->isAncestorOf( w ) ) ) return Hit::MaximizeButton;
	if ( w == m_grabber.data() || w == m_title.data() ) return Hit::Caption;

	if ( w == m_menuBar.data() && m_menuBar->actionAt( m_menuBar->mapFrom( this, p ) ) == nullptr ) return Hit::Caption;

	return Hit::Client;
}

void CFramelessMainWindow::SetEdgeCursor( Qt::Edges edges )
{
	if ( edges == m_cursorEdges ) return;

	if ( !m_cursorEdges )
	{
		// Entering the border: remember a cursor someone set on the window, to give it back.
		m_hadCursor = testAttribute( Qt::WA_SetCursor );
		if ( m_hadCursor ) m_savedCursor = cursor();
	}

	m_cursorEdges = edges;

	auto both = [&]( Qt::Edges e ) { return ( edges & e ) == e; };
	if ( both( Qt::LeftEdge | Qt::TopEdge ) || both( Qt::RightEdge | Qt::BottomEdge ) ) setCursor( Qt::SizeFDiagCursor );
	else if ( both( Qt::RightEdge | Qt::TopEdge ) || both( Qt::LeftEdge | Qt::BottomEdge ) ) setCursor( Qt::SizeBDiagCursor );
	else if ( edges & ( Qt::LeftEdge | Qt::RightEdge ) ) setCursor( Qt::SizeHorCursor );
	else if ( edges & ( Qt::TopEdge | Qt::BottomEdge ) ) setCursor( Qt::SizeVerCursor );
	else if ( m_hadCursor ) setCursor( m_savedCursor );
	else unsetCursor();
}

bool CFramelessMainWindow::eventFilter( QObject* watched, QEvent* e )
{
	const QEvent::Type type = e->type();
	if ( type != QEvent::MouseButtonPress && type != QEvent::MouseButtonDblClick && type != QEvent::MouseMove )
		return QMainWindow::eventFilter( watched, e );

	auto* widget = qobject_cast<QWidget*>( watched );
	if ( widget == nullptr || widget->window() != this ) return QMainWindow::eventFilter( watched, e );

	auto* me = static_cast<QMouseEvent*>( e );
	QPoint p = mapFromGlobal( me->globalPosition().toPoint() );
	Qt::Edges edges = EdgesAt( p );

	if ( type == QEvent::MouseMove )
	{
		if ( me->buttons() == Qt::NoButton ) SetEdgeCursor( edges );
		return QMainWindow::eventFilter( watched, e );
	}

	if ( me->button() != Qt::LeftButton || windowHandle() == nullptr ) return QMainWindow::eventFilter( watched, e );

	if ( edges && type == QEvent::MouseButtonPress )
	{
		windowHandle()->startSystemResize( edges );
		return true;
	}

	if ( HitAt( p ) == Hit::Caption )
	{
		if ( type == QEvent::MouseButtonDblClick )
		{
			if ( isMaximized() ) showNormal();
			else showMaximized();
		}
		else
		{
			windowHandle()->startSystemMove();
		}
		return true;
	}

	return QMainWindow::eventFilter( watched, e );
}

bool CFramelessMainWindow::event( QEvent* e )
{
	if ( e->type() == QEvent::WinIdChange || e->type() == QEvent::Show )
		frtbox::platform::InitFrameless( this );

	return QMainWindow::event( e );
}

bool CFramelessMainWindow::nativeEvent( const QByteArray& eventType, void* message, qintptr* result )
{
	if ( frtbox::platform::FramelessNativeEvent( this, eventType, message, result ) ) return true;
	return QMainWindow::nativeEvent( eventType, message, result );
}

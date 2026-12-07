// Behaviour reconstructed from the defs and from what the managed callers in engine/Sandbox.Tools expect.
#pragma once

#include "interop.tools.h"

#include <DockAreaWidget.h>
#include <DockComponentsFactory.h>
#include <DockManager.h>
#include <DockWidget.h>

#include <memory>
#include <type_traits>
#include <utility>

namespace frtbox
{
	// Mirrored by the managed StateFlag.
	int WidgetStateFlags( QWidget* widget );

	// Stock Qt matches stylesheet type selectors against the metaObject() class chain, so each managed type name
	// becomes a runtime meta-object class between the widget and its Qt class.
	class ManagedTypeNames
	{
	public:
		explicit ManagedTypeNames( const QMetaObject* qtClass ) : m_qtClass( qtClass ) {}
		virtual ~ManagedTypeNames() = default;

		// Names arrive most-derived first (Widget.NativeInit walks up from the managed type).
		void AddTypeName( const QByteArray& name );
		const QMetaObject* TypeMetaObject() const { return m_meta; }

	private:
		const QMetaObject* m_qtClass;
		QList<QByteArray> m_names;
		const QMetaObject* m_meta = nullptr;
	};

	void AddClassName( QWidget* widget, const QString& name );


	void Repolish( QWidget* widget );

	void LogWidgetChain( const char* what, QWidget* widget );

	void InitializeApplication();

	// Only to an existing native window: creating one here (winId()) while Qt tears the old one down rebuilds it mid-destruction.
	void ApplyDarkTitleBar( QWidget* window );

	QFont MeasureFont();

	// In automation the cursor is never the OS's.
	QPointF CursorPos();
	void WarpCursor( QPointF pos );

	void SetHeartbeat( bool enabled );

	QPixmap* LoadPixmap( const QString& filename );

	QPixmap GlyphPixmap( QString name, int size );

	namespace platform
	{
		bool IsForegroundWindow( QWidget* window );
		// False in `known` means the OS can't tell for us here and the keys Qt saw should answer.
		bool IsVirtualKeyDown( int virtualKey, bool& known );
		bool InputQueued();
		QPoint NativeCursorPos();
		void SetNativeCursorPos( const QPoint& pos );
		void SetDarkTitleBar( QWidget* window );
		QString LibraryDirectory();
		// QT_* variables a host sets at run time don't reach the C runtime's environment, where Qt reads them.
		void ImportQtEnvironment();
		void SuppressErrorDialogs();
		void AllowErrorDialogs();
		bool FramelessNativeEvent( CFramelessMainWindow* window, const QByteArray& eventType, void* message, qintptr* result );
		bool HasNativeFrameless();
		void InitFrameless( CFramelessMainWindow* window );
		QString StackTrace();

		// Begin before the QApplication exists, Ready once it does, End on shutdown.
		bool BeginQuietDesktop();
		void QuietDesktopReady();
		void EndQuietDesktop();
		bool IsQuietDesktop();
		void QuietDesktopStats( int* refusedActivations, int* parked, void** active, void** focus );
	}

	// Mouse buttons, keys, wheel and context menu reach managed unaccepted: it accepts what it handles.
	// A managed handler can run a nested event loop in which the widget is destroyed, so nothing touches `this` after a
	// managed call without checking it survived.
	template<class Base, class Managed>
	class ManagedWidget : public Base, public ManagedTypeNames
	{
	public:
		template<class... Args>
		explicit ManagedWidget( Managed managed, Args&&... args ) : Base( std::forward<Args>( args )... ), ManagedTypeNames( &Base::staticMetaObject ), m_managed( managed )
		{
		}

		Managed m_managed;
		bool m_darkMode = false;
		bool m_inBaseDoubleClick = false;

		const QMetaObject* metaObject() const override
		{
			const QMetaObject* names = TypeMetaObject();
			return names ? names : Base::metaObject();
		}

	protected:
		template<class F>
		bool CallManaged( F&& call )
		{
			QPointer<QObject> alive( this );
			call();
			return !alive.isNull();
		}

		// A widget destroyed during the call accepts the event: Qt's delivery loop would propagate it through the freed widget.
		template<class F>
		bool CallManaged( QEvent* e, F&& call )
		{
			if ( CallManaged( std::forward<F>( call ) ) ) return true;
			e->accept();
			return false;
		}

		template<class E, class F>
		static void BaseKeepingAccept( E* e, F&& base )
		{
			bool accepted = e->isAccepted();
			base();
			if ( accepted ) e->accept();
		}

		QWidget* PaintTarget()
		{
			if constexpr ( std::is_base_of_v<QAbstractScrollArea, Base> ) return this->viewport();
			else return this;
		}

		bool event( QEvent* e ) override
		{
			if ( e->type() == QEvent::ShortcutOverride )
			{
				if ( !CallManaged( e, [&] { m_managed.InternalShortcutOverrideEvent( static_cast<QKeyEvent*>( e ) ); } ) ) return true;
			}

			const QEvent::Type type = e->type();
			QPointer<QObject> alive( this );
			bool result = Base::event( e );
			if ( !alive )
			{
				// Destroyed by a handler: nothing may propagate the event to (or through) us.
				e->accept();
				return true;
			}

			switch ( type )
			{
				case QEvent::LayoutRequest:
				case QEvent::Resize:
				case QEvent::Show:
				case QEvent::Hide:
				case QEvent::WinIdChange:
					if ( !CallManaged( e, [&] { m_managed.InternalOnEvent( type ); } ) ) return result;
					break;
				default:
					break;
			}

			if ( m_darkMode && type == QEvent::WinIdChange )
				ApplyDarkTitleBar( this );

			return result;
		}

		void mousePressEvent( QMouseEvent* e ) override
		{
			// QWidget::mouseDoubleClickEvent's default calls this; the managed double-click handler already ran its press handling.
			if ( m_inBaseDoubleClick )
			{
				Base::mousePressEvent( e );
				return;
			}

			e->ignore();
			bool suppress = false;
			if ( !CallManaged( e, [&] { suppress = m_managed.InternalMousePressEvent( e ); } ) || suppress ) return;
			BaseKeepingAccept( e, [&] { Base::mousePressEvent( e ); } );
		}

		void mouseReleaseEvent( QMouseEvent* e ) override
		{
			e->ignore();
			bool suppress = false;
			if ( !CallManaged( e, [&] { suppress = m_managed.InternalMouseReleaseEvent( e ); } ) || suppress ) return;
			BaseKeepingAccept( e, [&] { Base::mouseReleaseEvent( e ); } );
		}

		void mouseDoubleClickEvent( QMouseEvent* e ) override
		{
			e->ignore();
			if ( !CallManaged( e, [&] { m_managed.InternalMouseDoubleClickEvent( e ); } ) ) return;

			QPointer<QObject> alive( this );
			m_inBaseDoubleClick = true;
			BaseKeepingAccept( e, [&] { Base::mouseDoubleClickEvent( e ); } );
			if ( alive ) m_inBaseDoubleClick = false;
		}

		void mouseMoveEvent( QMouseEvent* e ) override
		{
			if ( !CallManaged( e, [&] { m_managed.InternalMouseMoveEvent( e ); } ) ) return;
			Base::mouseMoveEvent( e );
		}

		void enterEvent( QEnterEvent* e ) override
		{
			if ( !CallManaged( e, [&] { m_managed.InternalMouseEnterEvent( e ); } ) ) return;
			Base::enterEvent( e );
		}

		void leaveEvent( QEvent* e ) override
		{
			if ( !CallManaged( e, [&] { m_managed.InternalMouseLeaveEvent( e ); } ) ) return;
			Base::leaveEvent( e );
		}

		void wheelEvent( QWheelEvent* e ) override
		{
			e->ignore();
			if ( !CallManaged( e, [&] { m_managed.InternalWheelEvent( e ); } ) || e->isAccepted() ) return;
			e->accept();
			Base::wheelEvent( e );
		}

		void contextMenuEvent( QContextMenuEvent* e ) override
		{
			e->ignore();
			if ( !CallManaged( e, [&] { m_managed.InternalContextMenuEvent( e ); } ) || e->isAccepted() ) return;
			e->accept();
			Base::contextMenuEvent( e );
		}

		void keyPressEvent( QKeyEvent* e ) override
		{
			e->ignore();
			if ( !CallManaged( e, [&] { m_managed.InternalKeyPressEvent( e ); } ) || e->isAccepted() ) return;
			e->accept();
			Base::keyPressEvent( e );
		}

		void keyReleaseEvent( QKeyEvent* e ) override
		{
			e->ignore();
			if ( !CallManaged( e, [&] { m_managed.InternalKeyReleaseEvent( e ); } ) || e->isAccepted() ) return;
			e->accept();
			Base::keyReleaseEvent( e );
		}

		void focusInEvent( QFocusEvent* e ) override
		{
			if ( !CallManaged( e, [&] { m_managed.InternalFocusInEvent( e->reason() ); } ) ) return;
			Base::focusInEvent( e );
		}

		void focusOutEvent( QFocusEvent* e ) override
		{
			if ( !CallManaged( e, [&] { m_managed.InternalFocusOutEvent( e->reason() ); } ) ) return;
			Base::focusOutEvent( e );
		}

		void resizeEvent( QResizeEvent* e ) override
		{
			Base::resizeEvent( e );
			m_managed.InternalOnResizeEvent( e );
		}

		void moveEvent( QMoveEvent* e ) override
		{
			Base::moveEvent( e );
			m_managed.InternalOnMoveEvent( e );
		}

		// Null, as Qt asks of a widget that paints on screen: on Windows Qt otherwise refuses WA_PaintOnScreen and paints
		// the widget from the backing store over its swap chain's frame.
		QPaintEngine* paintEngine() const override { return nullptr; }

		void paintEvent( QPaintEvent* e ) override
		{
			// Only the swap chain draws into a paint-on-screen widget's window
			if ( this->testAttribute( Qt::WA_PaintOnScreen ) ) return;

			QPointer<QObject> alive( this );
			auto* painter = new QPainter( PaintTarget() );
			bool painted = m_managed.InternalPaintEvent( painter, WidgetStateFlags( this ) );

			// Destroyed while painting: ending the painter would touch the dead device, so leak it.
			if ( !alive ) return;
			delete painter;

			if ( !painted ) Base::paintEvent( e );
		}

		bool focusNextPrevChild( bool next ) override
		{
			bool handled = false;
			if ( !CallManaged( [&] { handled = m_managed.InternalFocusNextPrevChild( next ); } ) || handled ) return true;
			return Base::focusNextPrevChild( next );
		}

		void dragEnterEvent( QDragEnterEvent* e ) override
		{
			bool accepted = false;
			if ( !CallManaged( e, [&] { accepted = m_managed.InternalDragEnterEvent( e ); } ) || accepted ) return;
			Base::dragEnterEvent( e );
		}

		void dragMoveEvent( QDragMoveEvent* e ) override
		{
			bool accepted = false;
			if ( !CallManaged( e, [&] { accepted = m_managed.InternalDragMoveEvent( e ); } ) || accepted ) return;
			Base::dragMoveEvent( e );
		}

		void dragLeaveEvent( QDragLeaveEvent* e ) override
		{
			bool accepted = false;
			if ( !CallManaged( e, [&] { accepted = m_managed.InternalDragLeaveEvent( e ); } ) || accepted ) return;
			Base::dragLeaveEvent( e );
		}

		void dropEvent( QDropEvent* e ) override
		{
			bool accepted = false;
			if ( !CallManaged( e, [&] { accepted = m_managed.InternalDropEvent( e ); } ) || accepted ) return;
			Base::dropEvent( e );
		}

		void closeEvent( QCloseEvent* e ) override
		{
			// true means the managed side refused the close (it has already ignored the event)
			bool refused = false;
			if ( !CallManaged( e, [&] { refused = m_managed.InternalCloseEvent( e ); } ) || refused ) return;
			Base::closeEvent( e );
		}

	public:
		QSize sizeHint() const override
		{
			QSize base = Base::sizeHint();
			if ( !m_managed.m_ObjectId ) return base;
			Vector v = m_managed.InternalSizeHint( base.width(), base.height() );
			return QSize( (int)v.x, (int)v.y );
		}

		QSize minimumSizeHint() const override
		{
			QSize base = Base::minimumSizeHint();
			if constexpr ( requires( const Managed& m ) { m.InternalMinimumSizeHint( 0, 0 ); } )
			{
				if ( !m_managed.m_ObjectId ) return base;
				Vector v = m_managed.InternalMinimumSizeHint( base.width(), base.height() );
				return QSize( (int)v.x, (int)v.y );
			}
			return base;
		}
	};
}

class CWidget : public frtbox::ManagedWidget<QWidget, Editor::Widget>
{
public:
	CWidget( QWidget* parent, Editor::Widget managed, bool darkMode );
};

class CFrame : public frtbox::ManagedWidget<QFrame, Editor::Frame>
{
public:
	CFrame( QWidget* parent, Editor::Frame managed );
	~CFrame() override;
};

class CLabel : public frtbox::ManagedWidget<QLabel, Editor::Label>
{
public:
	CLabel( QWidget* parent, Editor::Label managed );
};

class CPushButton : public frtbox::ManagedWidget<QPushButton, Editor::Button>
{
public:
	CPushButton( QWidget* parent, Editor::Button managed );
};

class CCheckBox : public frtbox::ManagedWidget<QCheckBox, Editor::Checkbox>
{
public:
	CCheckBox( QWidget* parent, Editor::Checkbox managed );
};

class CComboBox : public frtbox::ManagedWidget<QComboBox, Editor::ComboBox>
{
public:
	CComboBox( QWidget* parent, Editor::ComboBox managed );
};

class CLineEdit : public frtbox::ManagedWidget<QLineEdit, Editor::LineEdit>
{
public:
	CLineEdit( QWidget* parent, Editor::LineEdit managed );
	void SetValidation( const QString& regex );
	QRect cursorRect() const { return QLineEdit::cursorRect(); }
};

class CMenuBar : public frtbox::ManagedWidget<QMenuBar, Editor::MenuBar>
{
public:
	CMenuBar( QWidget* parent, Editor::MenuBar managed );
};

class CStatusBar : public frtbox::ManagedWidget<QStatusBar, Editor::StatusBar>
{
public:
	CStatusBar( QWidget* parent, Editor::StatusBar managed );
};

class CToolBar : public frtbox::ManagedWidget<QToolBar, Editor::ToolBar>
{
public:
	CToolBar( QWidget* parent, Editor::ToolBar managed );
};

class CPlainTextEdit : public frtbox::ManagedWidget<QPlainTextEdit, Editor::TextEdit>
{
public:
	CPlainTextEdit( QWidget* parent, Editor::TextEdit managed );
};

class CAbstractScrollArea : public frtbox::ManagedWidget<QAbstractScrollArea, Editor::BaseScrollWidget>
{
public:
	CAbstractScrollArea( QWidget* parent, Editor::BaseScrollWidget managed );
};

class CManagedGraphicsView : public frtbox::ManagedWidget<QGraphicsView, Editor::GraphicsView>
{
public:
	CManagedGraphicsView( QWidget* parent, Editor::GraphicsView managed );
};

class CFramelessMainWindow : public QMainWindow
{
public:
	explicit CFramelessMainWindow( QWidget* parent );

	void SetTitleBarWidgets( QPushButton* icon, QLabel* titleLabel, QMenuBar* menuBar, QWidget* grabber, QWidget* minimizeButton, QWidget* maximizeButton, QWidget* closeButton );

	enum class Hit { Client, Caption, MaximizeButton };

	Qt::Edges EdgesAt( const QPoint& localPos ) const;
	Hit HitAt( const QPoint& localPos ) const;

	static constexpr int ResizeBorder = 6;

protected:
	bool eventFilter( QObject* watched, QEvent* e ) override;
	bool event( QEvent* e ) override;
	bool nativeEvent( const QByteArray& eventType, void* message, qintptr* result ) override;

private:
	void SetEdgeCursor( Qt::Edges edges );

	QPointer<QPushButton> m_icon;
	QPointer<QLabel> m_title;
	QPointer<QMenuBar> m_menuBar;
	QPointer<QWidget> m_grabber;
	QPointer<QWidget> m_maximizeButton;
	Qt::Edges m_cursorEdges;
	bool m_hadCursor = false;
	QCursor m_savedCursor;
};

class CManagedMainWindow : public frtbox::ManagedWidget<CFramelessMainWindow, Editor::Window>
{
public:
	CManagedMainWindow( QWidget* parent, Editor::Window managed );
};

class CAction : public QAction
{
public:
	CAction( QObject* parent, Editor::Option managed );
	Editor::Option m_managed;
};

// The managed side owns the widget.
class CQNoDeleteWidgetAction : public QWidgetAction
{
public:
	explicit CQNoDeleteWidgetAction( QObject* parent );
	void setDefaultWidget( QWidget* widget );

protected:
	QWidget* createWidget( QWidget* parent ) override;
	void deleteWidget( QWidget* widget ) override;

private:
	QPointer<QWidget> m_widget;
};

class QVerticalLayout : public QVBoxLayout
{
public:
	explicit QVerticalLayout( QWidget* parent ) : QVBoxLayout( parent ) {}
};

class CQLinkableSplitter : public QSplitter
{
public:
	CQLinkableSplitter( Qt::Orientation orientation, QWidget* parent );
	void LinkWith( CQLinkableSplitter* other );

private:
	void Propagate();
	QList<QPointer<CQLinkableSplitter>> m_linked;
	bool m_syncing = false;
};

class CSystemTrayIcon : public QSystemTrayIcon
{
public:
	CSystemTrayIcon( QObject* parent, Editor::TrayIcon managed );
	Editor::TrayIcon m_managed;
};

void ClearLayout( QLayout* layout, bool deleteWidgets );

class CManagedGraphicsItem : public QGraphicsItem
{
public:
	CManagedGraphicsItem( QGraphicsItem* parent, Editor::GraphicsItem managed );
	~CManagedGraphicsItem() override;

	QRectF boundingRect() const override;
	QPainterPath shape() const override;
	bool contains( const QPointF& point ) const override;
	void paint( QPainter* painter, const QStyleOptionGraphicsItem* option, QWidget* widget ) override;
	void PrepareGeometryChange() { prepareGeometryChange(); }

	Editor::GraphicsItem m_managed;

	// GraphicsItemChange.ItemMoved on the managed side.
	static constexpr int ItemMovedChange = 34;

protected:
	// Graphics items aren't QObjects, so no QPointer.
	std::shared_ptr<bool> m_alive = std::make_shared<bool>( true );

	template<class F>
	bool CallManaged( F&& call )
	{
		std::shared_ptr<bool> alive = m_alive;
		s_managedDepth++;
		call();
		s_managedDepth--;
		return *alive;
	}

	// While managed item callbacks run, a position change was made by managed code, not by the user dragging.
	static inline int s_managedDepth = 0;

	// An item destroyed during the call accepts the event, so the scene stops delivering it.
	template<class F>
	bool CallManaged( QEvent* e, F&& call )
	{
		if ( CallManaged( std::forward<F>( call ) ) ) return true;
		e->accept();
		return false;
	}

protected:
	QVariant itemChange( GraphicsItemChange change, const QVariant& value ) override;
	void mousePressEvent( QGraphicsSceneMouseEvent* e ) override;
	void mouseReleaseEvent( QGraphicsSceneMouseEvent* e ) override;
	void mouseMoveEvent( QGraphicsSceneMouseEvent* e ) override;
	void hoverEnterEvent( QGraphicsSceneHoverEvent* e ) override;
	void hoverMoveEvent( QGraphicsSceneHoverEvent* e ) override;
	void hoverLeaveEvent( QGraphicsSceneHoverEvent* e ) override;
	void keyPressEvent( QKeyEvent* e ) override;
	void keyReleaseEvent( QKeyEvent* e ) override;
};

class CManagedLineGraphicsItem : public CManagedGraphicsItem
{
public:
	CManagedLineGraphicsItem( QGraphicsItem* parent, Editor::GraphicsItem managed );

	float HitWidth = 8.0f;

	void Clear();
	void MoveTo( const QPointF& p );
	void LineTo( const QPointF& p );
	void CubicTo( const QPointF& c1, const QPointF& c2, const QPointF& p );

	void paint( QPainter* painter );
	using CManagedGraphicsItem::paint;

	QRectF boundingRect() const override;
	QPainterPath shape() const override;
	bool contains( const QPointF& point ) const override;

private:
	QPainterPath m_path;
};

class ManagedGraphicsScene : public QGraphicsScene
{
public:
	ManagedGraphicsScene( QObject* parent, Editor::GraphicsScene managed ) : QGraphicsScene( parent ), m_managed( managed ) {}
	Editor::GraphicsScene m_managed;
};

class CQToolSceneWidget : public QWidget
{
public:
	explicit CQToolSceneWidget( QWidget* parent );

	void SetCreateSettingsButton( bool create ) { m_createSettingsButton = create; }
	void Init();
	Vector2D GetMousePositionScreen();
	int GetNativeWidth();
	int GetNativeHeight();
	void MarkSceneDirty() { m_dirty = true; }
	void StartRenderingLive() { m_live = true; }
	void StopRenderingLive() { m_live = false; }
	void RunFrame( float simulationRateMultiplier );
	void SetMouseControlType( int type ) { m_mouseControl = type; }
	void SetRenderOverlays( bool render ) { m_renderOverlays = render; }

	QPaintEngine* paintEngine() const override { return nullptr; }

protected:
	void paintEvent( QPaintEvent* ) override {}

private:
	bool m_createSettingsButton = false;
	bool m_dirty = true;
	bool m_live = false;
	bool m_renderOverlays = true;
	int m_mouseControl = 0;
};

enum { SCENE_MOUSE_CONTROL_NONE = 0, SCENE_MOUSE_CONTROL_ANYWHERE = 1 };

class CQUtils
{
public:
	static bool IsKeyPressed( Qt::Key key );
	static int GetWindowsVirtualKey( Qt::Key key );
	static QPointF GetNativeCursorPos();
	static void SetNativeCursorPos( const QPoint& pos );
	static QWidget* GetWidgetUnderCursor();
};

class WidgetUtil
{
public:
	typedef void ( *callback )( QObject* );
	typedef void ( *callback_menu )( QMenu* );

	static void OnObject_Destroyed( QObject* obj, callback method );
	static void OnMenu_AboutToShow( QMenu* obj, callback_menu method );
	static void OnMenu_AboutToHide( QMenu* obj, callback_menu method );
	static int GetChildrenCount( QObject* obj );
	static int GetChildren( QObject* obj, QObject** children, int max );
	static QGraphicsView* CreateGraphicsView( QWidget* parent, Editor::GraphicsView managed );
	static QGraphicsProxyWidget* CreateGraphicsProxy( QGraphicsItem* parent, Editor::GraphicsWidget managed );
	static void PostKeyEvent( QWidget* target, int key );
	static void PaintSetFont( QPainter* painter, const char* fontName, int size, int weight, bool italic, bool heightInPixels );
	static void SetWindowNoActivate( QWidget* widget );
	static void MakeWindowDraggable( QWidget* widget );
	static Vector4D MeasureText( QRectF rect, int flags, const char* text );
	static QString ElidedText( const char* text, int width, int mode, int flags );
	static QPolygonF ToQPolygonF( const InteropBytes& points );
	static void ConstrainToScreen( QWidget* widget );
};

class CSboxDockComponentsFactory : public ads::CDockComponentsFactory
{
public:
	static void Install();
};

class CSboxDocking
{
public:
	static bool SetSplitterProportions( ads::CDockAreaWidget* area, float* proportions, int count );
};

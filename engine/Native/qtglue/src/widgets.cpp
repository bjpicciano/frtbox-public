#include "qtglue/classes.h"

CWidget::CWidget( QWidget* parent, Editor::Widget managed, bool darkMode ) : ManagedWidget( managed, parent )
{
	m_darkMode = darkMode;

	// Qt only draws stylesheet backgrounds for widgets whose meta-object is exactly QWidget's; ours is
	// usually a managed type name (ManagedTypeNames), so ask for it outright.
	setAttribute( Qt::WA_StyledBackground );
}

CFrame::CFrame( QWidget* parent, Editor::Frame managed ) : ManagedWidget( managed, parent )
{
}

CFrame::~CFrame()
{
	// Lets the managed side release what it hangs off this widget (swap chains) while it still exists.
	m_managed.NativeDestroying();
}

CLabel::CLabel( QWidget* parent, Editor::Label managed ) : ManagedWidget( managed, parent )
{
}

CPushButton::CPushButton( QWidget* parent, Editor::Button managed ) : ManagedWidget( managed, parent )
{
	connect( this, &QAbstractButton::pressed, this, [this] { m_managed.InternalOnPressed(); } );
	connect( this, &QAbstractButton::released, this, [this] { m_managed.InternalOnReleased(); } );
	connect( this, &QAbstractButton::clicked, this, [this] { m_managed.InternalOnClicked(); } );
	connect( this, &QAbstractButton::toggled, this, [this] { m_managed.InternalOnToggled(); } );
}

CCheckBox::CCheckBox( QWidget* parent, Editor::Checkbox managed ) : ManagedWidget( managed, parent )
{
	connect( this, &QAbstractButton::pressed, this, [this] { m_managed.InternalOnPressed(); } );
	connect( this, &QAbstractButton::released, this, [this] { m_managed.InternalOnReleased(); } );
	connect( this, &QAbstractButton::clicked, this, [this] { m_managed.InternalOnClicked(); } );
	connect( this, &QAbstractButton::toggled, this, [this] { m_managed.InternalOnToggled(); } );
	connect( this, &QCheckBox::checkStateChanged, this, [this] { m_managed.InternalOnStateChanged(); } );
}

CComboBox::CComboBox( QWidget* parent, Editor::ComboBox managed ) : ManagedWidget( managed, parent )
{
	connect( this, &QComboBox::currentTextChanged, this, [this] { m_managed.InternalTextChanged(); } );
	connect( this, &QComboBox::currentIndexChanged, this, [this] { m_managed.InternalIndexChanged(); } );
}

CLineEdit::CLineEdit( QWidget* parent, Editor::LineEdit managed ) : ManagedWidget( managed, parent )
{
	connect( this, &QLineEdit::textChanged, this, [this]( const QString& s ) { m_managed.InternalTextChanged( s ); } );
	connect( this, &QLineEdit::textEdited, this, [this]( const QString& s ) { m_managed.InternalTextEdited( s ); } );
	connect( this, &QLineEdit::returnPressed, this, [this] { m_managed.InternalReturnPressed(); } );
	connect( this, &QLineEdit::editingFinished, this, [this] { m_managed.InternalEditingFinished(); } );
}

void CLineEdit::SetValidation( const QString& regex )
{
	if ( regex.isEmpty() )
	{
		setValidator( nullptr );
		return;
	}

	setValidator( new QRegularExpressionValidator( QRegularExpression( regex ), this ) );
}

CMenuBar::CMenuBar( QWidget* parent, Editor::MenuBar managed ) : ManagedWidget( managed, parent )
{
}

CStatusBar::CStatusBar( QWidget* parent, Editor::StatusBar managed ) : ManagedWidget( managed, parent )
{
}

CToolBar::CToolBar( QWidget* parent, Editor::ToolBar managed ) : ManagedWidget( managed, parent )
{
}

CPlainTextEdit::CPlainTextEdit( QWidget* parent, Editor::TextEdit managed ) : ManagedWidget( managed, parent )
{
	connect( this, &QPlainTextEdit::textChanged, this, [this] { m_managed.InternalTextChanged(); } );
}

CAbstractScrollArea::CAbstractScrollArea( QWidget* parent, Editor::BaseScrollWidget managed ) : ManagedWidget( managed, parent )
{
	auto changed = [this] { m_managed.InternalOnScrollChanged(); };
	connect( verticalScrollBar(), &QScrollBar::valueChanged, this, changed );
	connect( horizontalScrollBar(), &QScrollBar::valueChanged, this, changed );
	connect( verticalScrollBar(), &QScrollBar::rangeChanged, this, changed );
	connect( horizontalScrollBar(), &QScrollBar::rangeChanged, this, changed );
}

CManagedGraphicsView::CManagedGraphicsView( QWidget* parent, Editor::GraphicsView managed ) : ManagedWidget( managed, parent )
{
}

CAction::CAction( QObject* parent, Editor::Option managed ) : QAction( parent ), m_managed( managed )
{
	connect( this, &QAction::triggered, this, [this] { m_managed.InternalTriggered(); } );
	connect( this, &QAction::toggled, this, [this]( bool b ) { m_managed.InternalToggled( b ); } );
}

CQNoDeleteWidgetAction::CQNoDeleteWidgetAction( QObject* parent ) : QWidgetAction( parent )
{
}

void CQNoDeleteWidgetAction::setDefaultWidget( QWidget* widget )
{
	m_widget = widget;
}

QWidget* CQNoDeleteWidgetAction::createWidget( QWidget* parent )
{
	if ( !m_widget ) return nullptr;
	m_widget->setParent( parent );
	return m_widget;
}

void CQNoDeleteWidgetAction::deleteWidget( QWidget* widget )
{
	if ( widget == m_widget )
	{
		widget->hide();
		widget->setParent( nullptr );
		return;
	}

	QWidgetAction::deleteWidget( widget );
}

CQLinkableSplitter::CQLinkableSplitter( Qt::Orientation orientation, QWidget* parent ) : QSplitter( orientation, parent )
{
	connect( this, &QSplitter::splitterMoved, this, [this] { Propagate(); } );
}

void CQLinkableSplitter::LinkWith( CQLinkableSplitter* other )
{
	if ( other == nullptr || other == this ) return;
	if ( !m_linked.contains( other ) ) m_linked.append( other );
	if ( !other->m_linked.contains( this ) ) other->m_linked.append( this );
	Propagate();
}

void CQLinkableSplitter::Propagate()
{
	if ( m_syncing ) return;
	m_syncing = true;

	QList<int> sizes = this->sizes();
	for ( auto& other : m_linked )
	{
		if ( !other || other->m_syncing || other->count() != count() ) continue;
		other->m_syncing = true;
		other->setSizes( sizes );
		other->m_syncing = false;
	}

	m_syncing = false;
}

CSystemTrayIcon::CSystemTrayIcon( QObject* parent, Editor::TrayIcon managed ) : QSystemTrayIcon( parent ), m_managed( managed )
{
	connect( this, &QSystemTrayIcon::activated, this, [this] { m_managed.InternalActivated(); } );
	connect( this, &QSystemTrayIcon::messageClicked, this, [this] { m_managed.InternalMessageClicked(); } );
}

CQToolSceneWidget::CQToolSceneWidget( QWidget* parent ) : QWidget( parent )
{
	// A native window of its own that Qt never paints, so a renderer can own its surface.
	setAttribute( Qt::WA_NativeWindow );
	setAttribute( Qt::WA_PaintOnScreen );
	setAttribute( Qt::WA_NoSystemBackground );
	setAttribute( Qt::WA_OpaquePaintEvent );
	setMouseTracking( true );
	setFocusPolicy( Qt::StrongFocus );
}

void CQToolSceneWidget::Init()
{
	// Creates the native window now so its handle is valid for whoever embeds a renderer.
	winId();
}

Vector2D CQToolSceneWidget::GetMousePositionScreen()
{
	QPointF p = mapFromGlobal( QCursor::pos() );
	return Vector2D( (float)p.x(), (float)p.y() );
}

int CQToolSceneWidget::GetNativeWidth()
{
	return (int)qRound( width() * devicePixelRatioF() );
}

int CQToolSceneWidget::GetNativeHeight()
{
	return (int)qRound( height() * devicePixelRatioF() );
}

void CQToolSceneWidget::RunFrame( float )
{
	m_dirty = false;
}

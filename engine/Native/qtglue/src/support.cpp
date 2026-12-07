#include "qtglue/classes.h"

#include <QtCore/private/qmetaobjectbuilder_p.h>
#include <QtGui/private/qguiapplication_p.h>

// QMetaObjectBuilder is Qt private API, which only holds for the Qt it was written against
// (deps.json's pin). A different Qt must fail here, and the type names be re-verified with it.
static_assert( QT_VERSION == QT_VERSION_CHECK( 6, 8, 3 ), "toolframework2 uses Qt 6.8.3's private QMetaObjectBuilder; re-verify ManagedTypeNames before changing Qt" );

#include <atomic>
#include <algorithm>
#include <optional>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <mutex>
#include <vector>

namespace
{
	typedef void ( CC *StubCallback )( int slot, const char* name );
	typedef void ( CC *LogCallback )( int level, const char* message );

	std::atomic<StubCallback> g_stubCallback { nullptr };
	std::atomic<LogCallback> g_logCallback { nullptr };

	void Log( int level, const char* message )
	{
		if ( auto cb = g_logCallback.load() )
		{
			cb( level, message );
			return;
		}

		std::fprintf( stderr, "[qtglue] %s\n", message );
		std::fflush( stderr );
	}

	// Qt's messages go to our log instead of the debugger output or, for some builds, a dialog.
	void MessageHandler( QtMsgType type, const QMessageLogContext&, const QString& message )
	{
		int level = 0;
		switch ( type )
		{
			case QtDebugMsg: level = 0; break;
			case QtInfoMsg: level = 1; break;
			case QtWarningMsg: level = 2; break;
			case QtCriticalMsg: level = 3; break;
			case QtFatalMsg: level = 4; break;
		}

		static const QString traced = qEnvironmentVariable( "FRTBOX_QTGLUE_TRACE" );
		if ( !traced.isEmpty() && message.contains( traced ) )
		{
			Log( level, ( message + QStringLiteral( "\n" ) + frtbox::platform::StackTrace() ).toUtf8().constData() );
			return;
		}

		Log( level, message.toUtf8().constData() );
	}

	struct InstallMessageHandler
	{
		InstallMessageHandler() { qInstallMessageHandler( MessageHandler ); }
	} g_installMessageHandler;

	class KeyStateFilter : public QObject
	{
	public:
		QSet<int> held;

		bool eventFilter( QObject* watched, QEvent* e ) override
		{
			if ( e->type() == QEvent::KeyPress || e->type() == QEvent::KeyRelease )
			{
				auto* k = static_cast<QKeyEvent*>( e );
				if ( !k->isAutoRepeat() )
				{
					if ( e->type() == QEvent::KeyPress ) held.insert( k->key() );
					else held.remove( k->key() );
				}
			}
			else if ( e->type() == QEvent::ApplicationDeactivate )
			{
				held.clear();
			}

			return QObject::eventFilter( watched, e );
		}
	};

	// Valve's tool framework called the editor's global input hooks for all input. Input from the window system reaches a
	// top-level window before its widgets, so acting on windows only sees each event once.
	class GlobalInputFilter : public QObject
	{
	public:
		bool eventFilter( QObject* watched, QEvent* e ) override
		{
			switch ( e->type() )
			{
				case QEvent::Shortcut:
					return Editor::ManagedTools::GlobalShortcutPressed();
				default:
					break;
			}

			if ( !watched->isWindowType() ) return false;

			switch ( e->type() )
			{
				case QEvent::MouseButtonPress:
					Editor::ManagedTools::GlobalMousePressed( (int)static_cast<QMouseEvent*>( e )->button() );
					return false;
				case QEvent::MouseButtonRelease:
					Editor::ManagedTools::GlobalMouseReleased( (int)static_cast<QMouseEvent*>( e )->button() );
					return false;
				case QEvent::Wheel:
				{
					auto* w = static_cast<QWheelEvent*>( e );
					Editor::ManagedTools::GlobalMouseWheel( w->angleDelta().x(), w->angleDelta().y(), (int)w->modifiers() );
					return false;
				}
				case QEvent::KeyPress:
				case QEvent::KeyRelease:
					return Editor::ManagedTools::GlobalKeyPressed( e->type() == QEvent::KeyPress, static_cast<QKeyEvent*>( e ) );
				default:
					return false;
			}
		}
	};

	KeyStateFilter* g_keyState = nullptr;

	// In automation the OS cursor and key state are left alone.
	bool g_automation = false;

	class AutomationFilter : public QObject
	{
	public:
		bool eventFilter( QObject* watched, QEvent* e ) override
		{
			if ( e->type() == QEvent::Show && watched->isWidgetType() )
			{
				auto* w = static_cast<QWidget*>( watched );
				if ( w->isWindow() && !( w->windowType() == Qt::Popup || w->windowType() == Qt::ToolTip ) ) LogWindow( w );
			}

			return QObject::eventFilter( watched, e );
		}

		static void LogWindow( QWidget* w )
		{
			QStringList text;
			for ( QLabel* label : w->findChildren<QLabel*>() )
			{
				if ( !label->text().isEmpty() ) text.append( label->text() );
			}

			QString line = QStringLiteral( "[automation] window shown: '%1' (%2)%3%4" )
				.arg( w->windowTitle(), QString::fromUtf8( w->metaObject()->className() ) )
				.arg( w->isModal() ? QStringLiteral( " modal" ) : QString() )
				.arg( text.isEmpty() ? QString() : QStringLiteral( ": " ) + text.join( QStringLiteral( " | " ) ) );
			Log( 1, line.toUtf8().constData() );
		}
	};

	std::optional<QFont> g_measureFont;

	QHash<QString, QIcon> g_iconCache;
}

DLL_EXPORT void CC frtbox_qtglue_set_stub_callback( StubCallback cb ) { g_stubCallback = cb; }
DLL_EXPORT void CC frtbox_qtglue_set_log_callback( LogCallback cb ) { g_logCallback = cb; }
DLL_EXPORT void CC frtbox_qtglue_suppress_error_dialogs() { frtbox::platform::SuppressErrorDialogs(); }
// Both must be deps.json's pin.
DLL_EXPORT const char* CC frtbox_qtglue_qt_build_version() { return QT_VERSION_STR; }
DLL_EXPORT const char* CC frtbox_qtglue_qt_runtime_version() { return qVersion(); }

DLL_EXPORT void CC frtbox_qtglue_allow_error_dialogs() { frtbox::platform::AllowErrorDialogs(); }
DLL_EXPORT void CC frtbox_qtglue_set_automation( int on ) { g_automation = on != 0; }

DLL_EXPORT int CC frtbox_qtglue_input_pending()
{
	return qApp && frtbox::platform::InputQueued() ? 1 : 0;
}

// Without it Qt's objects are destroyed at process exit, from whichever thread exits, after the runtime is gone.
DLL_EXPORT void CC frtbox_qtglue_shutdown()
{
	if ( !qApp ) return;

	// Deleting one window can delete others (its popups, floating docks), so hold them weakly.
	QList<QPointer<QWidget>> windows;
	for ( QWidget* w : QApplication::topLevelWidgets() ) windows.append( w );

	for ( auto& w : windows )
	{
		if ( w && !w->parentWidget() ) delete w.data();
	}

	QCoreApplication::sendPostedEvents( nullptr, QEvent::DeferredDelete );
	g_iconCache.clear();
	g_measureFont.reset();
	delete qApp;
	frtbox::platform::EndQuietDesktop();
}

DLL_EXPORT int CC frtbox_qtglue_desktop_stats( int* refusedActivations, int* parked, void** active, void** focus )
{
	frtbox::platform::QuietDesktopStats( refusedActivations, parked, active, focus );
	return frtbox::platform::IsQuietDesktop() ? 1 : 0;
}

namespace frtbox
{
	void FatalError( const char* format, ... )
	{
		char buffer[2048];
		va_list args;
		va_start( args, format );
		std::vsnprintf( buffer, sizeof( buffer ), format, args );
		va_end( args );

		Log( 4, buffer );
		std::abort();
	}

	void ReportStub( int slot, const char* name )
	{
		// One flag per slot; the table is a few thousand entries.
		static std::vector<std::atomic<bool>> reported( 1 << 14 );
		if ( slot >= 0 && slot < (int)reported.size() && reported[slot].exchange( true ) ) return;

		if ( auto cb = g_stubCallback.load() )
		{
			cb( slot, name );
			return;
		}

		char buffer[512];
		std::snprintf( buffer, sizeof( buffer ), "unimplemented native function %s (tools slot %d) returned a default", name, slot );
		Log( 2, buffer );
	}

	int WidgetStateFlags( QWidget* w )
	{
		QStyle::State state = QStyle::State_None;
		if ( w->isEnabled() ) state |= QStyle::State_Enabled;
		if ( w->hasFocus() ) state |= QStyle::State_HasFocus;
		if ( w->underMouse() ) state |= QStyle::State_MouseOver;
		if ( w->isActiveWindow() ) state |= QStyle::State_Active;

		if ( auto* b = qobject_cast<QAbstractButton*>( w ) )
		{
			if ( b->isDown() ) state |= QStyle::State_Sunken;
			else state |= QStyle::State_Raised;
			if ( b->isCheckable() ) state |= b->isChecked() ? QStyle::State_On : QStyle::State_Off;
		}

		return (int)state;
	}

	void ManagedTypeNames::AddTypeName( const QByteArray& name )
	{
		if ( name.isEmpty() || m_names.contains( name ) ) return;
		m_names.append( name );

		// They live for the process: Qt keeps pointers to them in its stylesheet caches. GUI thread only.
		static QHash<QPair<const QMetaObject*, QByteArray>, QMetaObject*> cache;

		const QMetaObject* super = m_qtClass;
		for ( qsizetype i = m_names.size() - 1; i >= 0; i-- )
		{
			auto key = qMakePair( super, m_names[i] );
			QMetaObject*& mo = cache[key];
			if ( mo == nullptr )
			{
				// No methods or properties of its own, so every index Qt computes through it matches the
				// compiled Qt class underneath.
				QMetaObjectBuilder builder;
				builder.setClassName( m_names[i] );
				builder.setSuperClass( super );
				mo = builder.toMetaObject();
			}
			super = mo;
		}

		m_meta = super;
	}

	void AddClassName( QWidget* widget, const QString& name )
	{
		if ( auto* names = dynamic_cast<ManagedTypeNames*>( widget ) )
			names->AddTypeName( name.toLatin1() );
	}

	void Repolish( QWidget* widget )
	{
		widget->style()->unpolish( widget );
		widget->style()->polish( widget );
		widget->update();
	}

	void LogWidgetChain( const char* what, QWidget* widget )
	{
		QString text = QStringLiteral( "widget %1:" ).arg( QLatin1StringView( what ) );
		if ( widget == nullptr ) text += QStringLiteral( " none" );

		for ( QWidget* w = widget; w; w = w->parentWidget() )
		{
			QStringList classes;
			for ( const QMetaObject* mo = w->metaObject(); mo; mo = mo->superClass() ) classes << QLatin1StringView( mo->className() );
			QRect g = w->geometry();
			text += QStringLiteral( "\n  %1 \"%2\" %3x%4+%5+%6" ).arg( classes.join( u':' ), w->objectName() ).arg( g.width() ).arg( g.height() ).arg( g.x() ).arg( g.y() );
		}

		qInfo().noquote() << text;
	}

	QPixmap GlyphPixmap( QString name, int size )
	{
		if ( name.startsWith( QLatin1StringView( "toolimages:" ) ) ) name = name.mid( 11 );
		static const QRegularExpression glyphName( QStringLiteral( "^[a-z0-9_]+$" ) );
		if ( !glyphName.match( name ).hasMatch() ) return QPixmap();

		QFont font( QStringLiteral( "Material Symbols Outlined" ) );
		font.setPixelSize( size * 4 / 5 );
		if ( !QFontInfo( font ).family().startsWith( QLatin1StringView( "Material Symbols" ) ) ) return QPixmap();

		// A name the font has a ligature for shapes to one glyph about an em wide; any other comes out as its letters
		if ( QFontMetrics( font ).horizontalAdvance( name ) > size ) return QPixmap();

		QPixmap pixmap( size, size );
		pixmap.fill( Qt::transparent );
		QPainter painter( &pixmap );
		painter.setRenderHint( QPainter::TextAntialiasing );
		painter.setPen( Qt::white );
		painter.setFont( font );
		painter.drawText( pixmap.rect(), Qt::AlignCenter, name );
		return pixmap;
	}

	QPixmap* LoadPixmap( const QString& filename )
	{
		auto* pixmap = new QPixmap( filename );
		if ( !pixmap->isNull() ) return pixmap;

		if ( filename.startsWith( QLatin1StringView( "/image/" ) ) && pixmap->load( QStringLiteral( "toolimages:image/" ) + filename.mid( 7 ) ) )
			return pixmap;

		// A Material Symbols name, as upstream gives windows their icons (SetWindowIcon( "info" ))
		QPixmap glyph = GlyphPixmap( filename, 64 );
		if ( !glyph.isNull() )
		{
			*pixmap = glyph;
			return pixmap;
		}

		static QSet<QString> reported;
		if ( !reported.contains( filename ) )
		{
			reported.insert( filename );
			qWarning().noquote() << QStringLiteral( "image not found: %1" ).arg( filename );
		}
		return pixmap;
	}

	QFont MeasureFont()
	{
		return g_measureFont ? *g_measureFont : QApplication::font();
	}

	void ApplyDarkTitleBar( QWidget* window )
	{
		if ( window->isWindow() && window->internalWinId() ) platform::SetDarkTitleBar( window );
	}

	// The style sheets only paint what they name, so without a palette from the theme what they don't name is the platform
	// theme's. Fusion takes all its colours from the palette. Theme.QtColors is indexed by Qt's colour roles up to
	// PlaceholderText; the roles after it are Valve's Qt fork's. Stock Qt never paints NoRole, which the theme colours
	// for scroll area viewports, so it is painted here unless a style sheet paints that viewport.
	class ScrollSurfaceFilter : public QObject
	{
	public:
		bool eventFilter( QObject* watched, QEvent* e ) override
		{
			if ( e->type() == QEvent::Paint && watched->isWidgetType() )
			{
				auto* viewport = static_cast<QWidget*>( watched );
				auto* area = qobject_cast<QScrollArea*>( viewport->parentWidget() );
				if ( area == nullptr || area->viewport() != viewport || viewport->testAttribute( Qt::WA_StyledBackground ) ) return false;

				QPainter painter( viewport );
				painter.fillRect( static_cast<QPaintEvent*>( e )->rect(), viewport->palette().brush( QPalette::NoRole ) );
			}

			return false;
		}
	};

	void ApplyEditorTheme()
	{
		QApplication::setStyle( QStringLiteral( "Fusion" ) );
		QGuiApplication::styleHints()->setColorScheme( Qt::ColorScheme::Dark );

		if ( const Color* colors = Editor::Theme::GetPaletteColors() )
		{
			QPalette palette = QApplication::palette();
			for ( int role = 0; role <= QPalette::PlaceholderText; role++ )
			{
				const Color& c = colors[role];
				QColor color( c.r(), c.g(), c.b(), c.a() );
				palette.setColor( QPalette::Active, (QPalette::ColorRole)role, color );
				palette.setColor( QPalette::Inactive, (QPalette::ColorRole)role, color );

				// The theme has one set of colours; disabled text is the same colour at under half its strength
				bool text = role == QPalette::WindowText || role == QPalette::Text || role == QPalette::ButtonText || role == QPalette::BrightText || role == QPalette::HighlightedText || role == QPalette::PlaceholderText;
				if ( text ) color.setAlphaF( color.alphaF() * 0.45f );
				palette.setColor( QPalette::Disabled, (QPalette::ColorRole)role, color );
			}
			palette.setColor( QPalette::Accent, palette.color( QPalette::Active, QPalette::Highlight ) );
			QApplication::setPalette( palette );

			auto* surfaces = new ScrollSurfaceFilter();
			surfaces->setParent( qApp );
			qApp->installEventFilter( surfaces );
		}

		// Paint.SetDefaultFont's default size; the family is registered from core/fonts by ManagedTools.InitQt, after this
		CUtlString family = Editor::Theme::GetDefaultFont();
		if ( !family.IsEmpty() )
		{
			QFont font( QString::fromUtf8( family.Get() ) );
			font.setPointSizeF( 8 );
			font.setStyleHint( QFont::SansSerif );
			QApplication::setFont( font );
		}
	}

	void InitializeApplication()
	{
		if ( QApplication::instance() ) return;

		// A .NET host's Environment.SetEnvironmentVariable doesn't reach the C runtime copy Qt reads.
		platform::ImportQtEnvironment();

		// Our Qt plugins are deployed beside this library, not beside the host executable.
		QCoreApplication::addLibraryPath( platform::LibraryDirectory() + QStringLiteral( "/qtplugins" ) );

		// An explicit choice in the environment (offscreen for tests, wayland/xcb) wins.
		if ( qEnvironmentVariableIsEmpty( "QT_QPA_PLATFORM" ) )
		{
#if defined( _WIN32 )
			qputenv( "QT_QPA_PLATFORM", "windows:darkmode=2" );
#elif defined( __linux__ )
			qputenv( "QT_QPA_PLATFORM", "xcb" );
#endif
		}

#if defined( __linux__ )
		// The editor draws its menus in its own title bar; keep Qt from handing QMenuBar to a DBus global menu.
		QApplication::setAttribute( Qt::AA_DontUseNativeMenuBar );
#endif

		// A native child window (the renderer's viewport) would otherwise make all its siblings native too.
		QApplication::setAttribute( Qt::AA_DontCreateNativeWidgetSiblings );

		// Qt 6 always scales for high DPI and always uses high-DPI pixmaps; only the rounding is ours to choose.
		QApplication::setHighDpiScaleFactorRoundingPolicy( Qt::HighDpiScaleFactorRoundingPolicy::PassThrough );

		// Qt keeps argc/argv for the application's lifetime (xcb reads argv[0] for WM_CLASS).
		static int argc = 1;
		static char appName[] = "frtbox";
		static char* argv[] = { appName, nullptr };

		// Automation on the desktop's own window system: its windows are real, so they are kept quiet from the first one
		bool quiet = g_automation && qEnvironmentVariable( "QT_QPA_PLATFORM" ) != QLatin1String( "offscreen" ) && !qEnvironmentVariable( "QT_QPA_PLATFORM" ).startsWith( QLatin1String( "offscreen:" ) );
		if ( quiet && !platform::BeginQuietDesktop() )
			Log( 2, "[automation] this window system has no quiet desktop: the editor's windows reach the desktop" );

		// The OS's own pickers are modal shell windows out of the quiet desktop's reach: in automation the pickers are Qt's.
		if ( g_automation ) QApplication::setAttribute( Qt::AA_DontUseNativeDialogs );

		new QApplication( argc, argv );
		if ( quiet ) platform::QuietDesktopReady();

		ApplyEditorTheme();

		// Filters installed later run first: the held keys are recorded before a global hook can swallow a key
		auto* globalInput = new GlobalInputFilter();
		globalInput->setParent( qApp );
		qApp->installEventFilter( globalInput );

		g_keyState = new KeyStateFilter();
		g_keyState->setParent( qApp );
		qApp->installEventFilter( g_keyState );

		if ( g_automation )
		{
			auto* filter = new AutomationFilter();
			filter->setParent( qApp );
			qApp->installEventFilter( filter );
			Log( 1, QStringLiteral( "[automation] editor automation mode on the %1 platform" ).arg( QGuiApplication::platformName() ).toUtf8().constData() );
		}
	}


}

QIcon FindOrCreateQIcon( const char* name )
{
	auto& cache = g_iconCache;

	if ( name == nullptr || *name == 0 ) return QIcon();

	QString key = QString::fromUtf8( name );
	auto it = cache.find( key );
	if ( it != cache.end() ) return *it;

	QIcon icon;
	if ( QFileInfo::exists( key ) || key.startsWith( u':' ) ) icon = QIcon( key );
	else if ( QPixmap glyph = frtbox::GlyphPixmap( key, 64 ); !glyph.isNull() ) icon = QIcon( glyph );
	else icon = QIcon::fromTheme( key );

	cache.insert( key, icon );
	return icon;
}

void ClearLayout( QLayout* layout, bool deleteWidgets )
{
	if ( layout == nullptr ) return;

	while ( QLayoutItem* item = layout->takeAt( 0 ) )
	{
		if ( QWidget* w = item->widget() )
		{
			if ( deleteWidgets ) w->deleteLater();
			else w->setParent( nullptr );
		}
		else if ( QLayout* child = item->layout() )
		{
			ClearLayout( child, deleteWidgets );
		}

		// A child layout's item is the layout itself; deleting it deletes the layout.
		delete item;
	}
}

bool CQUtils::IsKeyPressed( Qt::Key key )
{
	switch ( key )
	{
		case Qt::Key_Shift: return QGuiApplication::queryKeyboardModifiers().testFlag( Qt::ShiftModifier );
		case Qt::Key_Control: return QGuiApplication::queryKeyboardModifiers().testFlag( Qt::ControlModifier );
		case Qt::Key_Alt: return QGuiApplication::queryKeyboardModifiers().testFlag( Qt::AltModifier );
		case Qt::Key_Meta: return QGuiApplication::queryKeyboardModifiers().testFlag( Qt::MetaModifier );
		default: break;
	}

	// The OS where it can say: once a renderer's native child window has focus, Qt sees no keys. Never in
	// automation, where the keyboard is the owner's.
	bool known = false;
	bool down = g_automation ? false : frtbox::platform::IsVirtualKeyDown( GetWindowsVirtualKey( key ), known );
	if ( known ) return down;

	return g_keyState && g_keyState->held.contains( key );
}

int CQUtils::GetWindowsVirtualKey( Qt::Key key )
{
	// Windows virtual-key codes are a stable, documented numbering, so the table needs no Windows headers.
	if ( key >= Qt::Key_A && key <= Qt::Key_Z ) return 'A' + ( key - Qt::Key_A );
	if ( key >= Qt::Key_0 && key <= Qt::Key_9 ) return '0' + ( key - Qt::Key_0 );
	if ( key >= Qt::Key_F1 && key <= Qt::Key_F24 ) return 0x70 + ( key - Qt::Key_F1 );

	switch ( key )
	{
		case Qt::Key_Backspace: return 0x08;
		case Qt::Key_Tab: case Qt::Key_Backtab: return 0x09;
		case Qt::Key_Clear: return 0x0C;
		case Qt::Key_Return: case Qt::Key_Enter: return 0x0D;
		case Qt::Key_Shift: return 0x10;
		case Qt::Key_Control: return 0x11;
		case Qt::Key_Alt: return 0x12;
		case Qt::Key_Pause: return 0x13;
		case Qt::Key_CapsLock: return 0x14;
		case Qt::Key_Escape: return 0x1B;
		case Qt::Key_Space: return 0x20;
		case Qt::Key_PageUp: return 0x21;
		case Qt::Key_PageDown: return 0x22;
		case Qt::Key_End: return 0x23;
		case Qt::Key_Home: return 0x24;
		case Qt::Key_Left: return 0x25;
		case Qt::Key_Up: return 0x26;
		case Qt::Key_Right: return 0x27;
		case Qt::Key_Down: return 0x28;
		case Qt::Key_Print: return 0x2C;
		case Qt::Key_Insert: return 0x2D;
		case Qt::Key_Delete: return 0x2E;
		case Qt::Key_Meta: return 0x5B;
		case Qt::Key_Menu: return 0x5D;
		case Qt::Key_NumLock: return 0x90;
		case Qt::Key_ScrollLock: return 0x91;
		case Qt::Key_Semicolon: return 0xBA;
		case Qt::Key_Plus: case Qt::Key_Equal: return 0xBB;
		case Qt::Key_Comma: return 0xBC;
		case Qt::Key_Minus: return 0xBD;
		case Qt::Key_Period: return 0xBE;
		case Qt::Key_Slash: return 0xBF;
		case Qt::Key_QuoteLeft: return 0xC0;
		case Qt::Key_BracketLeft: return 0xDB;
		case Qt::Key_Backslash: return 0xDC;
		case Qt::Key_BracketRight: return 0xDD;
		case Qt::Key_Apostrophe: return 0xDE;
		default: return 0;
	}
}

namespace
{
	// In automation the cursor is the one input arrives with, never the OS's, on the desktop's own platform too: nothing the
	// editor does reads or reaches the owner's mouse.
	bool OwnCursor() { return g_automation; }
}

void frtbox::SetHeartbeat( bool enabled )
{
	static QPointer<QTimer> timer;
	if ( !qApp ) return;
	if ( !timer )
	{
		timer = new QTimer( qApp );
		timer->setInterval( 8 );
		QObject::connect( timer, &QTimer::timeout, [] { Editor::ManagedTools::OnQtHeartbeat(); } );
	}

	if ( enabled && !timer->isActive() ) timer->start();
	else if ( !enabled ) timer->stop();
}

QPointF frtbox::CursorPos()
{
	if ( !OwnCursor() ) return QCursor::pos();
	QPointF p = QGuiApplicationPrivate::lastCursorPosition;
	return qIsFinite( p.x() ) && qIsFinite( p.y() ) ? p : QPointF();
}

void frtbox::WarpCursor( QPointF pos )
{
	if ( OwnCursor() ) QGuiApplicationPrivate::lastCursorPosition = pos;
	else QCursor::setPos( pos.toPoint() );
}

QPointF CQUtils::GetNativeCursorPos()
{
	// Native positions are in device pixels
	if ( g_automation ) return frtbox::CursorPos() * qApp->devicePixelRatio();
	return frtbox::platform::NativeCursorPos();
}

void CQUtils::SetNativeCursorPos( const QPoint& pos )
{
	if ( g_automation ) frtbox::WarpCursor( QPointF( pos ) / qApp->devicePixelRatio() );
	else frtbox::platform::SetNativeCursorPos( pos );
}

QWidget* CQUtils::GetWidgetUnderCursor()
{
	return QApplication::widgetAt( frtbox::CursorPos().toPoint() );
}

void WidgetUtil::OnObject_Destroyed( QObject* obj, callback method )
{
	if ( obj == nullptr || method == nullptr ) return;
	QObject::connect( obj, &QObject::destroyed, [method]( QObject* o ) { method( o ); } );
}

void WidgetUtil::OnMenu_AboutToShow( QMenu* obj, callback_menu method )
{
	if ( obj == nullptr || method == nullptr ) return;
	QObject::connect( obj, &QMenu::aboutToShow, obj, [obj, method]() { method( obj ); } );
}

void WidgetUtil::OnMenu_AboutToHide( QMenu* obj, callback_menu method )
{
	if ( obj == nullptr || method == nullptr ) return;
	QObject::connect( obj, &QMenu::aboutToHide, obj, [obj, method]() { method( obj ); } );
}

QPolygonF WidgetUtil::ToQPolygonF( const InteropBytes& points )
{
	struct Point { float x, y; };
	const int count = points.data == nullptr ? 0 : points.byteLength / (int)sizeof( Point );
	const auto* p = static_cast<const Point*>( points.data );
	QPolygonF polygon( count );
	for ( int i = 0; i < count; i++ ) polygon[i] = QPointF( p[i].x, p[i].y );
	return polygon;
}

int WidgetUtil::GetChildrenCount( QObject* obj )
{
	return obj ? (int)obj->children().size() : 0;
}

int WidgetUtil::GetChildren( QObject* obj, QObject** children, int max )
{
	if ( obj == nullptr || children == nullptr ) return 0;

	int i = 0;
	for ( QObject* child : obj->children() )
	{
		if ( i >= max ) break;
		children[i++] = child;
	}

	return i;
}

QGraphicsView* WidgetUtil::CreateGraphicsView( QWidget* parent, Editor::GraphicsView managed )
{
	return new CManagedGraphicsView( parent, managed );
}

QGraphicsProxyWidget* WidgetUtil::CreateGraphicsProxy( QGraphicsItem* parent, Editor::GraphicsWidget )
{
	return new QGraphicsProxyWidget( parent );
}

void WidgetUtil::PostKeyEvent( QWidget* target, int key )
{
	if ( target == nullptr ) return;
	QCoreApplication::postEvent( target, new QKeyEvent( QEvent::KeyPress, key, Qt::NoModifier ) );
}

void WidgetUtil::PaintSetFont( QPainter* painter, const char* fontName, int size, int weight, bool italic, bool heightInPixels )
{
	if ( painter == nullptr ) return;

	// An explicitly empty family is the platform's default (Windows' bitmap MS Sans Serif), not the editor's font
	QFont font;
	if ( fontName != nullptr && *fontName != 0 ) font.setFamily( QString::fromUtf8( fontName ) );
	if ( heightInPixels ) font.setPixelSize( qMax( 1, size ) );
	else font.setPointSize( qMax( 1, size ) );

	// Paint.SetFont sends 400 + cssWeight / 10 (a workaround for Qt 5's 0-99 weight scale); Qt 6 takes the
	// CSS weight directly, so undo the encoding.
	int css = ( weight - 400 ) * 10;
	if ( css <= 0 ) css = 400;
	font.setWeight( QFont::Weight( qBound( 1, css, 1000 ) ) );
	font.setItalic( italic );

	painter->setFont( font );
	g_measureFont = font;
}

void WidgetUtil::SetWindowNoActivate( QWidget* widget )
{
	if ( widget == nullptr ) return;
	widget->setAttribute( Qt::WA_ShowWithoutActivating );
	widget->setWindowFlag( Qt::WindowDoesNotAcceptFocus );
}

namespace
{
	class DragWindowFilter : public QObject
	{
	public:
		using QObject::QObject;

		bool eventFilter( QObject* watched, QEvent* e ) override
		{
			if ( e->type() == QEvent::MouseButtonPress )
			{
				auto* me = static_cast<QMouseEvent*>( e );
				auto* w = qobject_cast<QWidget*>( watched );
				if ( me->button() == Qt::LeftButton && w && w->window()->windowHandle() )
				{
					w->window()->windowHandle()->startSystemMove();
					return true;
				}
			}

			return QObject::eventFilter( watched, e );
		}
	};
}

void WidgetUtil::MakeWindowDraggable( QWidget* widget )
{
	if ( widget == nullptr ) return;
	widget->installEventFilter( new DragWindowFilter( widget ) );
}

Vector4D WidgetUtil::MeasureText( QRectF rect, int flags, const char* text )
{
	QFontMetricsF metrics( frtbox::MeasureFont() );
	QRectF r = metrics.boundingRect( rect, flags, QString::fromUtf8( text ) );
	return Vector4D( (float)r.x(), (float)r.y(), (float)r.width(), (float)r.height() );
}

QString WidgetUtil::ElidedText( const char* text, int width, int mode, int flags )
{
	QFontMetrics metrics( frtbox::MeasureFont() );
	return metrics.elidedText( QString::fromUtf8( text ), (Qt::TextElideMode)mode, width, flags );
}

void WidgetUtil::ConstrainToScreen( QWidget* widget )
{
	if ( widget == nullptr ) return;

	QRect geometry = widget->frameGeometry();
	QScreen* screen = QGuiApplication::screenAt( geometry.center() );
	if ( screen == nullptr ) screen = widget->screen();
	if ( screen == nullptr ) return;

	QRect avail = screen->availableGeometry();
	QPoint pos = geometry.topLeft();
	pos.setX( qBound( avail.left(), pos.x(), qMax( avail.left(), avail.right() - geometry.width() + 1 ) ) );
	pos.setY( qBound( avail.top(), pos.y(), qMax( avail.top(), avail.bottom() - geometry.height() + 1 ) ) );

	if ( pos != geometry.topLeft() ) widget->move( widget->pos() + ( pos - geometry.topLeft() ) );
}

void CSboxDockComponentsFactory::Install()
{
	ads::CDockComponentsFactory::setFactory( new CSboxDockComponentsFactory() );
}

bool CSboxDocking::SetSplitterProportions( ads::CDockAreaWidget* area, float* proportions, int count )
{
	if ( area == nullptr || proportions == nullptr || count <= 0 ) return false;

	auto* splitter = qobject_cast<QSplitter*>( area->parentWidget() );
	if ( splitter == nullptr ) return false;

	// A splitter also keeps areas Qt-ADS has hidden: they keep no space.
	QList<int> visible;
	for ( int i = 0; i < splitter->count(); i++ )
	{
		if ( !splitter->widget( i )->isHidden() ) visible.append( i );
	}
	if ( visible.size() != count ) return false;

	QList<int> sizes = splitter->sizes();
	int total = 0;
	for ( int s : sizes ) total += s;
	if ( total <= 0 ) total = splitter->orientation() == Qt::Horizontal ? splitter->width() : splitter->height();

	float sum = 0;
	for ( int i = 0; i < count; i++ ) sum += qMax( 0.0f, proportions[i] );
	if ( sum <= 0 ) return false;

	for ( int& size : sizes ) size = 0;
	for ( int i = 0; i < count; i++ ) sizes[visible[i]] = (int)( total * qMax( 0.0f, proportions[i] ) / sum );
	splitter->setSizes( sizes );
	return true;
}

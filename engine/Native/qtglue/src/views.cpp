#include "qtglue/classes.h"

#include <chrono>

namespace
{
	typedef void ( CC* ViewResized )( QWidget* widget, int width, int height );
	typedef void ( CC* ViewDestroyed )( QWidget* widget );

	struct ViewHost
	{
		ViewResized resized = nullptr;
		ViewDestroyed destroyed = nullptr;
	} g_host;

	double Milliseconds( std::chrono::steady_clock::duration d ) { return std::chrono::duration<double, std::milli>( d ).count(); }

	class ViewPresenter : public QObject
	{
	public:
		explicit ViewPresenter( QWidget* widget ) : QObject( widget ), m_widget( widget )
		{
			s_views.insert( widget, this );
			widget->installEventFilter( this );
		}

		~ViewPresenter() override
		{
			s_views.remove( m_widget );
			// The widget is being destroyed (its children go last): only its address is used
			if ( g_host.destroyed ) g_host.destroyed( m_widget );
		}

		static ViewPresenter* Find( QWidget* widget ) { return s_views.value( widget, nullptr ); }

		static QSize PixelSize( QWidget* widget )
		{
			qreal dpr = widget->devicePixelRatioF();
			return QSize( qMax( 1, qRound( widget->width() * dpr ) ), qMax( 1, qRound( widget->height() * dpr ) ) );
		}

		void Present( const uint8_t* rgba, int width, int height )
		{
			auto start = std::chrono::steady_clock::now();

			// RGB32 (0xffRRGGBB) is what the backing store blits without converting
			if ( m_image.width() != width || m_image.height() != height ) m_image = QImage( width, height, QImage::Format_RGB32 );
			for ( int y = 0; y < height; y++ )
			{
				const uint8_t* src = rgba + (size_t)y * width * 4;
				uint32_t* dst = reinterpret_cast<uint32_t*>( m_image.scanLine( y ) );
				// Whole words, so the compiler vectorizes the swap of red and blue
				for ( int x = 0; x < width; x++ )
				{
					uint32_t v;
					memcpy( &v, src + (size_t)x * 4, 4 );
					dst[x] = 0xff000000u | ( ( v & 0xffu ) << 16 ) | ( v & 0xff00u ) | ( ( v >> 16 ) & 0xffu );
				}
			}
			m_image.setDevicePixelRatio( m_widget->devicePixelRatioF() );

			presents++;
			lastPresentMs = Milliseconds( std::chrono::steady_clock::now() - start );
			m_widget->update();
		}

		int presents = 0;
		int paints = 0;
		double lastPresentMs = 0;
		double lastPaintMs = 0;

	protected:
		bool eventFilter( QObject* watched, QEvent* e ) override
		{
			if ( watched != m_widget ) return false;

			switch ( e->type() )
			{
				case QEvent::Paint:
					Paint();
					return true;
				case QEvent::Resize:
					if ( g_host.resized )
					{
						QSize size = PixelSize( m_widget );
						if ( size != m_reported )
						{
							m_reported = size;
							g_host.resized( m_widget, size.width(), size.height() );
						}
					}
					return false;
				default:
					return false;
			}
		}

	private:
		void Paint()
		{
			auto start = std::chrono::steady_clock::now();
			QPainter painter( m_widget );
			// Opaque pixels over everything: no blending
			painter.setCompositionMode( QPainter::CompositionMode_Source );
			QRectF target( QPointF( 0, 0 ), QSizeF( m_widget->size() ) );
			if ( m_image.isNull() ) painter.fillRect( target, Qt::black );
			else if ( m_image.deviceIndependentSize() == target.size() ) painter.drawImage( QPointF( 0, 0 ), m_image );
			else painter.drawImage( target, m_image );
			paints++;
			lastPaintMs = Milliseconds( std::chrono::steady_clock::now() - start );
		}

		QWidget* m_widget;
		QImage m_image;
		QSize m_reported;

		static inline QHash<QWidget*, ViewPresenter*> s_views;
	};
}

DLL_EXPORT void CC frtbox_qtglue_set_view_host( ViewResized resized, ViewDestroyed destroyed )
{
	g_host = { resized, destroyed };
}

DLL_EXPORT int CC frtbox_qtglue_view_attach( QWidget* widget, int* width, int* height )
{
	if ( widget == nullptr ) return 0;
	widget->setAttribute( Qt::WA_PaintOnScreen, false );
	if ( ViewPresenter::Find( widget ) == nullptr ) new ViewPresenter( widget );
	QSize size = ViewPresenter::PixelSize( widget );
	*width = size.width();
	*height = size.height();
	return 1;
}

// RGBA8, tightly packed rows, top first.
DLL_EXPORT int CC frtbox_qtglue_view_present( QWidget* widget, const uint8_t* rgba, int width, int height )
{
	auto* presenter = ViewPresenter::Find( widget );
	if ( presenter == nullptr || rgba == nullptr || width <= 0 || height <= 0 ) return 0;
	presenter->Present( rgba, width, height );
	return 1;
}

DLL_EXPORT int CC frtbox_qtglue_view_stats( QWidget* widget, int* presents, int* paints, double* presentMs, double* paintMs )
{
	auto* presenter = ViewPresenter::Find( widget );
	if ( presenter == nullptr ) return 0;
	*presents = presenter->presents;
	*paints = presenter->paints;
	*presentMs = presenter->lastPresentMs;
	*paintMs = presenter->lastPaintMs;
	return 1;
}

DLL_EXPORT int CC frtbox_qtglue_view_grab( QWidget* widget, const char16_t* path, int* width, int* height )
{
	if ( widget == nullptr || path == nullptr ) return 0;
	QImage image = widget->grab().toImage();
	*width = image.width();
	*height = image.height();
	return image.save( QString::fromUtf16( path ), "PNG" ) ? 1 : 0;
}

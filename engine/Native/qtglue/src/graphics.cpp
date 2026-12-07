#include "qtglue/classes.h"

CManagedGraphicsItem::CManagedGraphicsItem( QGraphicsItem* parent, Editor::GraphicsItem managed ) : QGraphicsItem( parent ), m_managed( managed )
{
	// Needed for ItemPositionHasChanged and friends to reach itemChange.
	setFlag( ItemSendsGeometryChanges );
}

namespace
{
	// QGraphicsItem::mouseMoveEvent moves every selected movable item: those position changes are the user dragging.
	int g_userDragDepth = 0;
}

CManagedGraphicsItem::~CManagedGraphicsItem()
{
	*m_alive = false;

	// Leave the scene while still a CManagedGraphicsItem: removal asks for the bounding rect, pure once this destructor has run.
	if ( QGraphicsScene* s = scene() ) s->removeItem( this );
}

QRectF CManagedGraphicsItem::boundingRect() const
{
	return m_managed.InternalGetBoundingRect();
}

QPainterPath CManagedGraphicsItem::shape() const
{
	QPainterPath path;
	path.addRect( m_managed.InternalGetPaintRect() );
	return path;
}

bool CManagedGraphicsItem::contains( const QPointF& point ) const
{
	return boundingRect().contains( point ) && m_managed.Contains( Vector( (float)point.x(), (float)point.y(), 0 ) );
}

void CManagedGraphicsItem::paint( QPainter* painter, const QStyleOptionGraphicsItem* option, QWidget* )
{
	m_managed.InternalPaint( painter, option ? (int)option->state : 0 );
}

QVariant CManagedGraphicsItem::itemChange( GraphicsItemChange change, const QVariant& value )
{
	QVariant result = QGraphicsItem::itemChange( change, value );

	if ( !CallManaged( [&] { m_managed.InternalItemChange( (int)change ); } ) ) return result;

	if ( change == ItemPositionHasChanged && g_userDragDepth > 0 && s_managedDepth == 0 )
		CallManaged( [&] { m_managed.InternalItemChange( ItemMovedChange ); } );

	return result;
}

void CManagedGraphicsItem::mousePressEvent( QGraphicsSceneMouseEvent* e )
{
	if ( !CallManaged( e, [&] { m_managed.InternalMousePressEvent( e ); } ) ) return;

	// Ignored by managed, the press falls through to items below; otherwise the item keeps the grab to get the move and release.
	if ( !e->isAccepted() ) return;
	QGraphicsItem::mousePressEvent( e );
	e->accept();
}

void CManagedGraphicsItem::mouseReleaseEvent( QGraphicsSceneMouseEvent* e )
{
	if ( !CallManaged( e, [&] { m_managed.InternalMouseReleaseEvent( e ); } ) ) return;
	QGraphicsItem::mouseReleaseEvent( e );
}

void CManagedGraphicsItem::mouseMoveEvent( QGraphicsSceneMouseEvent* e )
{
	if ( !CallManaged( e, [&] { m_managed.InternalMouseMoveEvent( e ); } ) ) return;

	g_userDragDepth++;
	QGraphicsItem::mouseMoveEvent( e );
	g_userDragDepth--;
}

void CManagedGraphicsItem::hoverEnterEvent( QGraphicsSceneHoverEvent* e )
{
	if ( !CallManaged( e, [&] { m_managed.InternalHoverEnterEvent( e ); } ) ) return;
	QGraphicsItem::hoverEnterEvent( e );
}

void CManagedGraphicsItem::hoverMoveEvent( QGraphicsSceneHoverEvent* e )
{
	if ( !CallManaged( e, [&] { m_managed.InternalHoverMoveEvent( e ); } ) ) return;
	QGraphicsItem::hoverMoveEvent( e );
}

void CManagedGraphicsItem::hoverLeaveEvent( QGraphicsSceneHoverEvent* e )
{
	if ( !CallManaged( e, [&] { m_managed.InternalHoverLeaveEvent( e ); } ) ) return;
	QGraphicsItem::hoverLeaveEvent( e );
}

void CManagedGraphicsItem::keyPressEvent( QKeyEvent* e )
{
	e->ignore();
	if ( !CallManaged( e, [&] { m_managed.InternalKeyPressEvent( e ); } ) || e->isAccepted() ) return;
	QGraphicsItem::keyPressEvent( e );
}

void CManagedGraphicsItem::keyReleaseEvent( QKeyEvent* e )
{
	e->ignore();
	if ( !CallManaged( e, [&] { m_managed.InternalKeyReleaseEvent( e ); } ) || e->isAccepted() ) return;
	QGraphicsItem::keyReleaseEvent( e );
}

CManagedLineGraphicsItem::CManagedLineGraphicsItem( QGraphicsItem* parent, Editor::GraphicsItem managed ) : CManagedGraphicsItem( parent, managed )
{
}

void CManagedLineGraphicsItem::Clear()
{
	prepareGeometryChange();
	m_path = QPainterPath();
}

void CManagedLineGraphicsItem::MoveTo( const QPointF& p )
{
	prepareGeometryChange();
	m_path.moveTo( p );
}

void CManagedLineGraphicsItem::LineTo( const QPointF& p )
{
	prepareGeometryChange();
	m_path.lineTo( p );
}

void CManagedLineGraphicsItem::CubicTo( const QPointF& c1, const QPointF& c2, const QPointF& p )
{
	prepareGeometryChange();
	m_path.cubicTo( c1, c2, p );
}

void CManagedLineGraphicsItem::paint( QPainter* painter )
{
	if ( painter == nullptr ) return;
	painter->save();
	painter->setBrush( Qt::NoBrush );
	painter->drawPath( m_path );
	painter->restore();
}

QPainterPath CManagedLineGraphicsItem::shape() const
{
	QPainterPathStroker stroker;
	stroker.setWidth( qMax( 1.0f, HitWidth ) );
	stroker.setCapStyle( Qt::RoundCap );
	return stroker.createStroke( m_path );
}

QRectF CManagedLineGraphicsItem::boundingRect() const
{
	// Room for the painted pen as well as the hit area.
	qreal margin = qMax<qreal>( HitWidth, 8.0 );
	return m_path.boundingRect().adjusted( -margin, -margin, margin, margin );
}

bool CManagedLineGraphicsItem::contains( const QPointF& point ) const
{
	return shape().contains( point ) && m_managed.Contains( Vector( (float)point.x(), (float)point.y(), 0 ) );
}

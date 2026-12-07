// Stands in for the closed engine headers the generated bindings include; nothing here comes from Valve or Facepunch headers.
#pragma once

#include <QtCore/QtCore>
#include <QtGui/QtGui>
#include <QtWidgets/QtWidgets>

#include <cstdint>

#include "qtglue/interop.h"

#if defined( _WIN32 )
	#define FRTBOX_EXPORT __declspec( dllexport )
	#define CC __stdcall
#else
	#define FRTBOX_EXPORT __attribute__( ( visibility( "default" ) ) )
	#define CC
#endif

// extern "C" so the igen_ and frtbox_ entry points keep their plain names inside the generated namespaces.
#define DLL_EXPORT extern "C" FRTBOX_EXPORT

// Nothing needs doing at the boundary: Qt doesn't throw.
#define CALL_FROM_MANAGED_START()
#define CALL_FROM_MANAGED_END()

#define Assert( x ) ( (void)0 )

namespace frtbox
{
	[[noreturn]] void FatalError( const char* format, ... );

	void ReportStub( int slot, const char* name );
}

#define Plat_FatalError frtbox::FatalError
#define FRTBOX_STUB( slot, name ) frtbox::ReportStub( slot, name )

typedef int64_t int64;
typedef uint64_t uint64;
typedef uint32_t uint32;
typedef uint16_t uint16;
typedef uint8_t uint8;

// Layouts match the managed structs they are declared against in the defs.
struct Vector
{
	float x, y, z;
	Vector() : x( 0 ), y( 0 ), z( 0 ) {}
	Vector( float x_, float y_, float z_ ) : x( x_ ), y( y_ ), z( z_ ) {}
};

struct Vector2D
{
	float x, y;
	Vector2D() : x( 0 ), y( 0 ) {}
	Vector2D( float x_, float y_ ) : x( x_ ), y( y_ ) {}
};

struct Vector4D
{
	float x, y, z, w;
	Vector4D() : x( 0 ), y( 0 ), z( 0 ), w( 0 ) {}
	Vector4D( float x_, float y_, float z_, float w_ ) : x( x_ ), y( y_ ), z( z_ ), w( w_ ) {}
};

struct Color
{
	uint8 _r, _g, _b, _a;
	Color() : _r( 0 ), _g( 0 ), _b( 0 ), _a( 0 ) {}
	Color( int r_, int g_, int b_, int a_ = 255 ) : _r( (uint8)r_ ), _g( (uint8)g_ ), _b( (uint8)b_ ), _a( (uint8)a_ ) {}
	int r() const { return _r; }
	int g() const { return _g; }
	int b() const { return _b; }
	int a() const { return _a; }
	operator QColor() const { return QColor( _r, _g, _b, _a ); }
};

static_assert( sizeof( Vector ) == 12, "Vector must match Vector3" );
static_assert( sizeof( Vector2D ) == 8, "Vector2D must match Vector2" );
static_assert( sizeof( Vector4D ) == 16, "Vector4D must match Vector4" );
static_assert( sizeof( Color ) == 4, "Color must match Color32" );
static_assert( sizeof( QRectF ) == 32, "QRectF must match the managed QRectF (four doubles)" );

// Opaque and int-sized like their managed enums: the startup struct-size check names them.
enum GDClassType_t : int;
enum InputOutputType_t : int;

QIcon FindOrCreateQIcon( const char* name );

class CFramelessMainWindow;

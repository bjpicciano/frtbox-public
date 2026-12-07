// Owned ranges come from std::malloc: managed releases them with the same C runtime's free (the UCRT on Windows, glibc elsewhere).
#pragma once

#include <QtCore/QByteArray>
#include <QtCore/QString>

#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <string>
#include <utility>

namespace frtbox::interop
{
	inline void* CopyTerminated( const void* source, size_t size )
	{
		auto* copy = static_cast<char*>( std::malloc( size + 1 ) );
		if ( copy == nullptr ) return nullptr;
		if ( size > 0 ) std::memcpy( copy, source, size );
		copy[size] = 0;
		return copy;
	}
}

// Layout of Sandbox.InteropData: { IntPtr data; int byteLength; uint needsFree; }.
struct InteropBytes
{
	void* data = nullptr;
	int byteLength = 0;
	uint32_t needsFree = 0;

	InteropBytes() = default;

	static InteropBytes Allocate( size_t size )
	{
		InteropBytes bytes;
		// An empty value still has storage: only a default value is null
		bytes.data = std::malloc( size > 0 ? size : 1 );
		if ( bytes.data == nullptr ) return {};
		bytes.byteLength = (int)size;
		bytes.needsFree = 1;
		return bytes;
	}

	static InteropBytes Copy( const void* source, size_t size )
	{
		InteropBytes bytes = Allocate( size );
		if ( bytes.data != nullptr && size > 0 ) std::memcpy( bytes.data, source, size );
		return bytes;
	}

	void Free()
	{
		if ( needsFree && data != nullptr ) std::free( data );
		*this = {};
	}

	InteropBytes( const QByteArray& bytes ) : InteropBytes( Copy( bytes.constData(), (size_t)bytes.size() ) ) {}

	operator QByteArray() const { return data == nullptr ? QByteArray() : QByteArray( static_cast<const char*>( data ), byteLength ); }
};

class CUtlString
{
public:
	CUtlString() = default;
	explicit CUtlString( char* owned ) : text( owned ) {}
	CUtlString( const CUtlString& ) = delete;
	CUtlString& operator=( const CUtlString& ) = delete;
	CUtlString( CUtlString&& other ) noexcept : text( std::exchange( other.text, nullptr ) ) {}
	CUtlString& operator=( CUtlString&& other ) noexcept
	{
		if ( this != &other )
		{
			std::free( text );
			text = std::exchange( other.text, nullptr );
		}
		return *this;
	}
	~CUtlString() { std::free( text ); }

	const char* Get() const { return text != nullptr ? text : ""; }
	const char* String() const { return Get(); }
	bool IsEmpty() const { return text == nullptr || *text == 0; }
	operator QString() const { return QString::fromUtf8( Get() ); }

private:
	char* text = nullptr;
};

struct InteropString
{
	const char* data = nullptr;
	int byteLength = 0;
	uint32_t needsFree = 0;

	InteropString() = default;
	InteropString( std::nullptr_t ) {}
	InteropString( const char* text ) { if ( text != nullptr ) *this = Copy( text, std::strlen( text ) ); }
	InteropString( const std::string& text ) { *this = Copy( text.data(), text.size() ); }
	InteropString( const QByteArray& utf8 ) { *this = Copy( utf8.constData(), (size_t)utf8.size() ); }
	// A null QString reads as an empty string, as Qt's own text getters return one for "none"
	InteropString( const QString& text ) { const QByteArray utf8 = text.toUtf8(); *this = Copy( utf8.constData(), (size_t)utf8.size() ); }
	InteropString( const CUtlString& text ) { *this = Copy( text.Get(), std::strlen( text.Get() ) ); }

	// Only for text that stays valid until managed has decoded it (an interned name).
	static InteropString BorrowString( const char* text )
	{
		InteropString result;
		if ( text == nullptr ) return result;
		result.data = text;
		result.byteLength = (int)std::strlen( text );
		return result;
	}

	static InteropString Copy( const char* text, size_t length )
	{
		InteropString result;
		result.data = static_cast<const char*>( frtbox::interop::CopyTerminated( text, length ) );
		if ( result.data == nullptr ) return {};
		result.byteLength = (int)length;
		result.needsFree = 1;
		return result;
	}

	CUtlString TakeCallbackResult()
	{
		if ( data == nullptr ) return {};
		char* owned = needsFree ? const_cast<char*>( data ) : static_cast<char*>( frtbox::interop::CopyTerminated( data, (size_t)byteLength ) );
		*this = {};
		return CUtlString( owned );
	}
};

// An inline body's result, converted while the body's locals are still alive.
template<typename Wire, auto Convert>
struct InteropInlineResult
{
	Wire value{};

	InteropInlineResult() = default;

	template<typename T>
	InteropInlineResult( T&& result ) : value( Convert( std::forward<T>( result ) ) ) {}
};

static_assert( sizeof( InteropBytes ) == 16 && sizeof( InteropString ) == 16, "InteropBytes and InteropString must match Sandbox.InteropData" );

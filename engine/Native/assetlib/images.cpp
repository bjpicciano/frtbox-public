// Nothing here reads a file: the importer reads it and hashes what it read.

#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

#define STB_IMAGE_IMPLEMENTATION
#define STBI_NO_STDIO
#define STBI_FAILURE_USERMSG
#include "stb_image.h"

#define TINYEXR_IMPLEMENTATION
#define TINYEXR_USE_MINIZ 1
#define TINYEXR_USE_STB_ZLIB 0
#define TINYEXR_USE_THREAD 0
#include "miniz.h"
#include "tinyexr.h"

#if defined(_WIN32)
#define FRT_API extern "C" __declspec(dllexport)
#else
#define FRT_API extern "C" __attribute__((visibility("default")))
#endif

static void set_error( char *error, int error_size, const char *message )
{
	if ( error && error_size > 0 ) snprintf( error, (size_t)error_size, "%s", message ? message : "unknown error" );
}

FRT_API void *frt_image_load( const unsigned char *data, int size, int *width, int *height, int *channels, int *is_float, char *error, int error_size )
{
	*width = *height = *channels = *is_float = 0;
	if ( !data || size <= 0 )
	{
		set_error( error, error_size, "no data" );
		return nullptr;
	}

	if ( IsEXRFromMemory( data, (size_t)size ) == TINYEXR_SUCCESS )
	{
		float *rgba = nullptr;
		const char *message = nullptr;
		int w = 0, h = 0;
		if ( LoadEXRFromMemory( &rgba, &w, &h, data, (size_t)size, &message ) != TINYEXR_SUCCESS )
		{
			set_error( error, error_size, message );
			FreeEXRErrorMessage( message );
			return nullptr;
		}
		*width = w;
		*height = h;
		*channels = 4;
		*is_float = 1;
		return rgba;
	}

	int w = 0, h = 0, n = 0;
	void *pixels;
	if ( stbi_is_hdr_from_memory( data, size ) )
	{
		pixels = stbi_loadf_from_memory( data, size, &w, &h, &n, 4 );
		*is_float = 1;
	}
	else
	{
		pixels = stbi_load_from_memory( data, size, &w, &h, &n, 4 );
	}
	if ( !pixels )
	{
		set_error( error, error_size, stbi_failure_reason() );
		return nullptr;
	}
	*width = w;
	*height = h;
	*channels = n;
	return pixels;
}

// stb_image and tinyexr both allocate with malloc
FRT_API void frt_image_free( void *pixels ) { free( pixels ); }

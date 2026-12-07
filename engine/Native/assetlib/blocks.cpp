// bc7enc is Rich Geldreich's, MIT.

#include <stdint.h>
#include <string.h>
#include <mutex>

#include "bc7enc.h"
#include "bc7decomp.h"

#if defined(_WIN32)
#define FRT_API extern "C" __declspec(dllexport)
#else
#define FRT_API extern "C" __attribute__((visibility("default")))
#endif

static std::once_flag initialised;

FRT_API int frt_bc7_encode( const uint8_t *rgba, int width, int height, int perceptual, uint8_t *out )
{
	if ( !rgba || !out || width <= 0 || height <= 0 ) return 0;
	std::call_once( initialised, bc7enc_compress_block_init );

	bc7enc_compress_block_params params;
	bc7enc_compress_block_params_init( &params );
	if ( !perceptual ) bc7enc_compress_block_params_init_linear_weights( &params );

	const int bw = ( width + 3 ) / 4, bh = ( height + 3 ) / 4;
	uint8_t block[16 * 4];
	for ( int by = 0; by < bh; by++ )
	{
		for ( int bx = 0; bx < bw; bx++ )
		{
			for ( int y = 0; y < 4; y++ )
			{
				const int sy = by * 4 + y < height ? by * 4 + y : height - 1;
				for ( int x = 0; x < 4; x++ )
				{
					const int sx = bx * 4 + x < width ? bx * 4 + x : width - 1;
					memcpy( block + ( y * 4 + x ) * 4, rgba + ( (size_t)sy * width + sx ) * 4, 4 );
				}
			}
			bc7enc_compress_block( out + ( (size_t)by * bw + bx ) * 16, block, &params );
		}
	}
	return bw * bh;
}

FRT_API int frt_bc7_decode( const uint8_t *blocks, int width, int height, uint8_t *rgba )
{
	if ( !blocks || !rgba || width <= 0 || height <= 0 ) return 0;
	const int bw = ( width + 3 ) / 4, bh = ( height + 3 ) / 4;
	bc7decomp::color_rgba texels[16];
	for ( int by = 0; by < bh; by++ )
	{
		for ( int bx = 0; bx < bw; bx++ )
		{
			if ( !bc7decomp::unpack_bc7( blocks + ( (size_t)by * bw + bx ) * 16, texels ) ) return 0;
			for ( int y = 0; y < 4 && by * 4 + y < height; y++ )
				for ( int x = 0; x < 4 && bx * 4 + x < width; x++ )
					memcpy( rgba + ( (size_t)( by * 4 + y ) * width + bx * 4 + x ) * 4, &texels[y * 4 + x], 4 );
		}
	}
	return 1;
}

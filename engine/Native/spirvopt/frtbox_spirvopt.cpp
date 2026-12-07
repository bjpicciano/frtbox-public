#include "spirv-tools/optimizer.hpp"

#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <sstream>
#include <string>
#include <vector>

#ifdef _WIN32
#define FRTBOX_EXPORT extern "C" __declspec( dllexport )
#else
#define FRTBOX_EXPORT extern "C" __attribute__( ( visibility( "default" ) ) )
#endif

#ifndef FRTBOX_SPIRVOPT_VERSION
#error "FRTBOX_SPIRVOPT_VERSION names the SPIRV-Tools release and this shim's revision"
#endif

static char* Copy( const std::string& text )
{
	auto copy = static_cast<char*>( std::malloc( text.size() + 1 ) );
	if ( copy ) std::memcpy( copy, text.c_str(), text.size() + 1 );
	return copy;
}

FRTBOX_EXPORT const char* SpirvOptimizerVersion()
{
	return FRTBOX_SPIRVOPT_VERSION;
}

FRTBOX_EXPORT void SpirvOptimizerFree( void* memory )
{
	std::free( memory );
}

// The module isn't validated first: the compiler that made it did.
FRTBOX_EXPORT int SpirvOptimizerRun( const char* recipe, const uint32_t* words, size_t wordCount, uint32_t** output, size_t* outputWords, char** messages )
{
	*output = nullptr;
	*outputWords = 0;
	*messages = nullptr;
	try
	{
		std::string log;
		spvtools::Optimizer optimizer( SPV_ENV_VULKAN_1_2 );
		optimizer.SetMessageConsumer( [&log]( spv_message_level_t level, const char*, const spv_position_t&, const char* message ) {
			if ( level > SPV_MSG_WARNING ) return;
			log += message;
			log += '\n';
		} );

		std::vector<std::string> flags;
		std::istringstream in( recipe ? recipe : "" );
		for ( std::string flag; in >> flag; ) flags.push_back( flag );
		if ( !optimizer.RegisterPassesFromFlags( flags ) )
		{
			*messages = Copy( "the recipe has a flag spirv-opt doesn't take: " + log );
			return 0;
		}

		spvtools::OptimizerOptions options;
		options.set_run_validator( false );
		std::vector<uint32_t> result;
		if ( !optimizer.Run( words, wordCount, &result, options ) )
		{
			*messages = Copy( log.empty() ? "spirv-opt failed" : log );
			return 0;
		}

		auto words_out = static_cast<uint32_t*>( std::malloc( result.size() * sizeof( uint32_t ) ) );
		if ( !words_out )
		{
			*messages = Copy( "out of memory" );
			return 0;
		}

		std::memcpy( words_out, result.data(), result.size() * sizeof( uint32_t ) );
		*output = words_out;
		*outputWords = result.size();
		return 1;
	}
	catch ( const std::exception& e )
	{
		*messages = Copy( std::string( "spirv-opt threw: " ) + e.what() );
		return 0;
	}
	catch ( ... )
	{
		*messages = Copy( "spirv-opt threw" );
		return 0;
	}
}

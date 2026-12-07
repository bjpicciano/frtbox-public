cmake_minimum_required( VERSION 3.24 )
project( frtbox_qtglue LANGUAGES CXX )

set( CMAKE_CXX_STANDARD 20 )
set( CMAKE_CXX_STANDARD_REQUIRED ON )
set( CMAKE_CXX_VISIBILITY_PRESET hidden )
set( CMAKE_VISIBILITY_INLINES_HIDDEN ON )

if( NOT QTGLUE_GENERATED_DIR )
	message( FATAL_ERROR "QTGLUE_GENERATED_DIR must point at InteropGen's Qt output (run qtglue.py build)" )
endif()

find_package( Qt6 REQUIRED COMPONENTS Core Gui Widgets Svg )
find_package( qtadvanceddocking-qt6 REQUIRED )

set( QTGLUE_SOURCES
	src/support.cpp
	src/widgets.cpp
	src/mainwindow.cpp
	src/graphics.cpp
	src/testing.cpp
	src/views.cpp
	${QTGLUE_GENERATED_DIR}/interop.tools.cpp
)

if( WIN32 )
	# The build audit tells ours from Valve's toolframework2 by its version resource
	enable_language( RC )
	list( APPEND QTGLUE_SOURCES src/platform_win32.cpp src/faults_win32.cpp src/version.rc )
else()
	list( APPEND QTGLUE_SOURCES src/platform_posix.cpp )
endif()

add_library( toolframework2 SHARED ${QTGLUE_SOURCES} )

target_include_directories( toolframework2 PRIVATE include ${QTGLUE_GENERATED_DIR} )
# Qt is pinned, so its private API is too.
target_link_libraries( toolframework2 PRIVATE Qt6::Core Qt6::CorePrivate Qt6::Gui Qt6::GuiPrivate Qt6::Widgets Qt6::Svg ads::qtadvanceddocking-qt6 )
target_precompile_headers( toolframework2 PRIVATE include/qtglue/prelude.h )

# The managed side loads bin/<platform>/toolframework2.dll or libtoolframework2.so (Interop.GetNativeLibraryName).
if( WIN32 )
	set_target_properties( toolframework2 PROPERTIES PREFIX "" IMPORT_PREFIX "" )
	target_link_libraries( toolframework2 PRIVATE dwmapi )
else()
	set_target_properties( toolframework2 PROPERTIES INSTALL_RPATH "$ORIGIN" BUILD_WITH_INSTALL_RPATH ON )
	target_link_libraries( toolframework2 PRIVATE ${CMAKE_DL_LIBS} )
endif()

option( QTGLUE_ASAN "Build with AddressSanitizer" OFF )
if( QTGLUE_ASAN )
	target_compile_options( toolframework2 PRIVATE -fsanitize=address -fno-omit-frame-pointer )
	target_link_options( toolframework2 PRIVATE -fsanitize=address )
endif()

if( CMAKE_CXX_COMPILER_ID MATCHES "Clang|GNU" )
	# The generated thunks call members Qt 6 deprecates; the rest is noise from generated code.
	target_compile_options( toolframework2 PRIVATE -Wno-deprecated-declarations -Wno-unused-parameter -Wno-unused-variable -Wno-unreachable-code-return )
	if( MINGW )
		target_link_options( toolframework2 PRIVATE -Wl,--no-undefined )
	endif()
endif()

install( TARGETS toolframework2 RUNTIME DESTINATION . LIBRARY DESTINATION . ARCHIVE EXCLUDE_FROM_ALL )

set( QTGLUE_RUNTIME_TARGETS Qt6::Core Qt6::Gui Qt6::Widgets Qt6::Svg ads::qtadvanceddocking-qt6 )
foreach( t IN LISTS QTGLUE_RUNTIME_TARGETS )
	install( FILES $<TARGET_FILE:${t}> DESTINATION . )
	if( NOT WIN32 )
		# The SONAME link the library actually loads.
		install( FILES $<TARGET_SONAME_FILE:${t}> DESTINATION . )
	endif()
endforeach()

function( qtglue_install_plugin target folder )
	if( TARGET ${target} )
		install( FILES $<TARGET_FILE:${target}> DESTINATION qtplugins/${folder} )
	endif()
endfunction()

if( WIN32 )
	qtglue_install_plugin( Qt6::QWindowsIntegrationPlugin platforms )
	qtglue_install_plugin( Qt6::QModernWindowsStylePlugin styles )
	qtglue_install_plugin( Qt6::QWindowsVistaStylePlugin styles )
else()
	qtglue_install_plugin( Qt6::QXcbIntegrationPlugin platforms )
	qtglue_install_plugin( Qt6::QWaylandIntegrationPlugin platforms )
	# xcb's own libraries and ICU, which the Qt libraries load through their RUNPATH.
	get_target_property( _qtcore_location Qt6::Core LOCATION )
	get_filename_component( _qtlib "${_qtcore_location}" DIRECTORY )
	file( GLOB _qtextra "${_qtlib}/libQt6XcbQpa.so*" "${_qtlib}/libQt6DBus.so*" "${_qtlib}/libicu*.so*" )
	install( FILES ${_qtextra} DESTINATION . )
endif()
qtglue_install_plugin( Qt6::QOffscreenIntegrationPlugin platforms )
qtglue_install_plugin( Qt6::QSvgPlugin imageformats )
qtglue_install_plugin( Qt6::QSvgIconPlugin iconengines )
qtglue_install_plugin( Qt6::QICOPlugin imageformats )
qtglue_install_plugin( Qt6::QJpegPlugin imageformats )
qtglue_install_plugin( Qt6::QGifPlugin imageformats )

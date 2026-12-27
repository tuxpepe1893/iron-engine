cmake_minimum_required(VERSION 3.22)
project(iron_physics LANGUAGES C CXX)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
set(CMAKE_ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib")
set(BOX3D_UNIT_TESTS OFF CACHE BOOL "" FORCE)
if(GODOT_PRECISION STREQUAL "double")
    set(BOX3D_DOUBLE_PRECISION ON CACHE BOOL "" FORCE)
else()
    set(BOX3D_DOUBLE_PRECISION OFF CACHE BOOL "" FORCE)
endif()
# These bindings are private to the two built-in adapters. Preserve the full
# engine snapshot for ABI checks, but avoid compiling unrelated editor classes.
# Keep the generated input timestamp stable when the selected API hasn't changed.
find_package(Python3 REQUIRED COMPONENTS Interpreter)
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS
    engine_api.json physics_profile.json godot-cpp/build_profile.py)
execute_process(
    COMMAND "${Python3_EXECUTABLE}" "${CMAKE_CURRENT_SOURCE_DIR}/godot-cpp/build_profile.py"
        "${CMAKE_CURRENT_SOURCE_DIR}/physics_profile.json" "${CMAKE_CURRENT_SOURCE_DIR}/engine_api.json"
        "${CMAKE_CURRENT_BINARY_DIR}/physics_api.tmp"
    COMMAND_ERROR_IS_FATAL ANY
)
configure_file("${CMAKE_CURRENT_BINARY_DIR}/physics_api.tmp" "${CMAKE_CURRENT_BINARY_DIR}/physics_api.json" COPYONLY)
set(GODOTCPP_CUSTOM_API_FILE "${CMAKE_CURRENT_BINARY_DIR}/physics_api.json" CACHE FILEPATH "" FORCE)
set(GODOTCPP_PRECISION "${GODOT_PRECISION}" CACHE STRING "" FORCE)
add_subdirectory(godot-cpp physics-bindings)
set_target_properties(godot-cpp PROPERTIES OUTPUT_NAME godot-cpp ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib")
if(MSVC)
    set_target_properties(godot-cpp PROPERTIES PREFIX "")
endif()
add_subdirectory(box3d)
file(GLOB BOX2D_SOURCES CONFIGURE_DEPENDS box2d/src/*.c)
add_library(box2d STATIC ${BOX2D_SOURCES})
target_include_directories(box2d PUBLIC box2d/include)
target_compile_features(box2d PRIVATE c_std_17)
if(NOT MSVC)
    target_compile_options(box2d PRIVATE -ffp-contract=off)
elseif(NOT CMAKE_C_COMPILER_ID STREQUAL "Clang" AND CMAKE_C_COMPILER_ARCHITECTURE_ID MATCHES "^(x64|X86)$")
    set_source_files_properties(box2d/src/contact_solver_w8.c PROPERTIES COMPILE_OPTIONS "/arch:AVX2")
endif()
file(GLOB_RECURSE ADAPTER_SOURCES CONFIGURE_DEPENDS godot-box2d/src/*.cpp godot-box3d/src/*.cpp)
add_library(iron-physics STATIC ${ADAPTER_SOURCES} initialize.cpp)
target_include_directories(iron-physics PRIVATE godot-box2d/src godot-box3d/src)
target_link_libraries(iron-physics PUBLIC godot-cpp box2d box3d)
target_compile_features(iron-physics PRIVATE cxx_std_17)
target_precompile_headers(iron-physics PRIVATE godot-box3d/src/precompiled.hpp)

# Keep archive paths stable with multi-configuration generators (Visual Studio).
foreach(target iron-physics godot-cpp box2d box3d)
    foreach(config DEBUG RELEASE RELWITHDEBINFO MINSIZEREL)
        set_target_properties(${target} PROPERTIES ARCHIVE_OUTPUT_DIRECTORY_${config} "${CMAKE_BINARY_DIR}/lib")
    endforeach()
endforeach()

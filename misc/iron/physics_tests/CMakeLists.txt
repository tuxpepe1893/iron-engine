cmake_minimum_required(VERSION 3.22)
project(iron_physics_contract_tests LANGUAGES C CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
get_filename_component(IRON_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../.." ABSOLUTE)

# shape_pair exercises the Box2D adapter's shape-pair helpers against the vendored Box2D (compiled the same way as in
# thirdparty/iron/CMakeLists.txt). Run it with ctest.
file(GLOB BOX2D_SOURCES CONFIGURE_DEPENDS "${IRON_ROOT}/thirdparty/iron/box2d/src/*.c")
add_library(box2d STATIC ${BOX2D_SOURCES})
target_include_directories(box2d PUBLIC "${IRON_ROOT}/thirdparty/iron/box2d/include" PRIVATE "${IRON_ROOT}/thirdparty/iron/box2d/src")
target_compile_features(box2d PRIVATE c_std_17)
if(NOT MSVC)
    target_compile_options(box2d PRIVATE -ffp-contract=off)
endif()
add_executable(shape_pair shape_pair.cpp)
target_link_libraries(shape_pair PRIVATE box2d)
target_include_directories(shape_pair PRIVATE "${IRON_ROOT}/thirdparty/iron/godot-box2d/src/shapes")
enable_testing()
add_test(NAME box2d_shape_pair COMMAND shape_pair)

# The checks are static_asserts, so building the object library is the test.
set(IRON_GODOT_CPP_BUILD "" CACHE PATH "godot-cpp build tree with generated bindings (bin/iron-physics/<platform>-<arch>-<precision>/physics-bindings)")
if(NOT EXISTS "${IRON_GODOT_CPP_BUILD}/gen/include/godot_cpp/classes/physics_test_motion_parameters3d.hpp")
    message(FATAL_ERROR "Set IRON_GODOT_CPP_BUILD to the physics-bindings build directory after building the Iron physics adapters.")
endif()
add_library(object_id_bindings OBJECT object_id_bindings.cpp)
target_include_directories(object_id_bindings PRIVATE
    "${IRON_ROOT}/thirdparty/iron/godot-cpp/include"
    "${IRON_GODOT_CPP_BUILD}/gen/include")

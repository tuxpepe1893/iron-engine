cmake_minimum_required(VERSION 3.22)
project(iron_physics_binding_tests LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
get_filename_component(IRON_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../.." ABSOLUTE)

# The checks are static_asserts, so building the object library is the test.
set(IRON_GODOT_CPP_BUILD "" CACHE PATH "godot-cpp build tree with generated bindings (bin/iron-physics/<platform>-<arch>-<precision>/godot-cpp)")
if(NOT IRON_GODOT_CPP_BUILD)
    message(FATAL_ERROR "Set IRON_GODOT_CPP_BUILD to the godot-cpp build tree that contains gen/include.")
endif()
add_library(object_id_bindings OBJECT object_id_bindings.cpp)
target_include_directories(object_id_bindings PRIVATE
    "${IRON_ROOT}/thirdparty/iron/godot-cpp/include"
    "${IRON_GODOT_CPP_BUILD}/gen/include")

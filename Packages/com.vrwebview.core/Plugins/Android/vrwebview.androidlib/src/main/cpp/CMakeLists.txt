cmake_minimum_required(VERSION 3.22.1)
project(vrwebview CXX)

add_library(vrwebview SHARED vrwebview.cpp)
target_include_directories(vrwebview PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/Unity)
set_target_properties(vrwebview PROPERTIES CXX_STANDARD 17 CXX_STANDARD_REQUIRED ON)
target_compile_options(vrwebview PRIVATE -fno-exceptions -fno-rtti -Wall)
target_link_options(vrwebview PRIVATE -Wl,-z,max-page-size=16384)
# libvulkan is not linked: entry points are resolved through Unity's device. The plugin deliberately
# needs nothing from the C++ runtime library.
target_link_libraries(vrwebview android mediandk log EGL GLESv3)

cmake_minimum_required(VERSION 3.25)
project(thetis_vst3_probe LANGUAGES CXX)

set(SMTG_ENABLE_VST3_PLUGIN_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VST3_HOSTING_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VSTGUI_SUPPORT OFF CACHE BOOL "" FORCE)
add_subdirectory(../third_party/vst3sdk sdk)

add_executable(thetis_vst3_probe main.cpp
    ../third_party/vst3sdk/public.sdk/source/vst/hosting/plugprovider.cpp
    ../third_party/vst3sdk/public.sdk/source/vst/hosting/module_win32.cpp)
target_compile_features(thetis_vst3_probe PRIVATE cxx_std_17)
target_link_libraries(thetis_vst3_probe PRIVATE sdk_hosting)
target_compile_options(thetis_vst3_probe PRIVATE /EHsc)

add_library(thetis_vst3_bridge SHARED bridge.cpp
    ../third_party/vst3sdk/public.sdk/source/common/memorystream.cpp
    ../third_party/vst3sdk/public.sdk/source/vst/hosting/plugprovider.cpp
    ../third_party/vst3sdk/public.sdk/source/vst/hosting/module_win32.cpp)
target_compile_features(thetis_vst3_bridge PRIVATE cxx_std_17)
target_compile_options(thetis_vst3_bridge PRIVATE /EHsc)
target_link_libraries(thetis_vst3_bridge PRIVATE sdk_hosting)

add_executable(thetis_vst3_bridge_test bridge_test.cpp)
target_compile_features(thetis_vst3_bridge_test PRIVATE cxx_std_17)
target_compile_options(thetis_vst3_bridge_test PRIVATE /EHsc)
target_link_libraries(thetis_vst3_bridge_test PRIVATE thetis_vst3_bridge)

# This process scans one module at a time. Thetis launches --inspect in a
# separate child process so a faulty third-party plug-in cannot kill the radio.
add_executable(thetis_vst3_scan scanner.cpp
    ../third_party/vst3sdk/public.sdk/source/vst/hosting/module_win32.cpp)
target_compile_features(thetis_vst3_scan PRIVATE cxx_std_17)
target_compile_options(thetis_vst3_scan PRIVATE /EHsc)
target_link_libraries(thetis_vst3_scan PRIVATE sdk_hosting)

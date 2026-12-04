# Native C++20 / Vulkan / D3D11 bridge DLL for SpektraLab Windows (2.5.0).
# Reuses battle-tested decode/ICC/EXIF/encoding code from engine/host/.

set(SPEKTRALAB_WIN_HOST_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../../engine/host")
set(SPEKTRALAB_WIN_STB_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../../engine/third_party/stb")
set(SPEKTRALAB_WIN_ENGINE_INC "${CMAKE_CURRENT_SOURCE_DIR}/../../../engine/include")
set(SPEKTRALAB_WIN_ENGINE_SRC "${CMAKE_CURRENT_SOURCE_DIR}/../../../engine/src")

add_library(spektralab_win_native SHARED
    spk_win_native.h
    internal.hpp
    native_engine.cpp
    frame_decoder.cpp
    layer2_processor.cpp
    d3d11_viewport.cpp
    export_writer.cpp
    "${SPEKTRALAB_WIN_HOST_DIR}/image_io.cpp"
    "${SPEKTRALAB_WIN_HOST_DIR}/output.cpp"
    "${SPEKTRALAB_WIN_HOST_DIR}/platform.cpp"
    "${SPEKTRALAB_WIN_HOST_DIR}/stb_impl.cpp"
    "${SPEKTRALAB_WIN_HOST_DIR}/tiff_ifd.cpp"
    "${SPEKTRALAB_WIN_HOST_DIR}/white_balance.cpp"
)

set_target_properties(spektralab_win_native PROPERTIES
    OUTPUT_NAME "spektralab_win_native"
    PREFIX ""
    CXX_STANDARD 20
    CXX_STANDARD_REQUIRED ON
)

target_compile_definitions(spektralab_win_native PRIVATE
    SPK_WIN_NATIVE_EXPORTS
    NOMINMAX
    _USE_MATH_DEFINES
)

if(MSVC)
    target_compile_options(spektralab_win_native PRIVATE /W3 /bigobj)
endif()

target_include_directories(spektralab_win_native
    PUBLIC
        "${CMAKE_CURRENT_SOURCE_DIR}"
        "${SPEKTRALAB_WIN_ENGINE_INC}"
    PRIVATE
        "${SPEKTRALAB_WIN_HOST_DIR}"
        "${SPEKTRALAB_WIN_ENGINE_SRC}"
        "${SPEKTRALAB_WIN_STB_DIR}"
)

target_link_libraries(spektralab_win_native PRIVATE
    spektralab_engine
    spektralab_core
    spk_image_io
    spk_libraw
    d3d11
    dxgi
    d3dcompiler
    windowscodecs
    ole32
    gdi32
    user32
    ws2_32
    shell32
)

add_dependencies(spektralab_win_native spektralab_vulkan_resources)

if(BUILD_TESTING)
    add_executable(spk_win_native_tests
        tests/win_native_tests.cpp
    )
    set_target_properties(spk_win_native_tests PROPERTIES
        CXX_STANDARD 20
        CXX_STANDARD_REQUIRED ON
    )
    target_compile_definitions(spk_win_native_tests PRIVATE
        NOMINMAX
        _USE_MATH_DEFINES
    )
    target_include_directories(spk_win_native_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}"
        "${SPEKTRALAB_WIN_ENGINE_INC}"
        "${SPEKTRALAB_WIN_ENGINE_SRC}"
    )
    target_link_libraries(spk_win_native_tests PRIVATE
        spektralab_win_native
        spektralab_core
        user32
    )
    add_dependencies(spk_win_native_tests spektralab_vulkan_resources)
    add_test(NAME spk_win_native_tests
        COMMAND spk_win_native_tests "${CMAKE_BINARY_DIR}/engine/resources" "${CMAKE_CURRENT_BINARY_DIR}/win-native-test-artifacts")
endif()

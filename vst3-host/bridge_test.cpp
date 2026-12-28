#include <cmath>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <vector>
#include <windows.h>

extern "C" {
__declspec(dllimport) void* __cdecl ThetisVst3Open(const wchar_t*, const wchar_t*, double, int) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3Process(void*, double*, int) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3Latency(void*) noexcept;
__declspec(dllimport) void __cdecl ThetisVst3Close(void*) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3ParameterCount(void*) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3ParameterInfo(void*, int, wchar_t*, int,
    unsigned int*, int*, double*, int*) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3SetParameter(void*, unsigned int, double) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3OpenEditor(void*, void*, int*, int*) noexcept;
__declspec(dllimport) void __cdecl ThetisVst3CloseEditor(void*) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3SaveState(void*, void*, int) noexcept;
__declspec(dllimport) int __cdecl ThetisVst3LoadState(void*, const void*, int) noexcept;
__declspec(dllimport) const char* __cdecl ThetisVst3LastOpenError() noexcept;
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 4 && argc != 5 && argc != 6) return 2;
    const int frames = _wtoi(argv[3]);
    if (frames < 1 || frames > 32768) return 2;
    auto* effect = ThetisVst3Open(argv[1], argv[2], 48000.0, frames);
    if (!effect) { std::cerr << "open failed: " << ThetisVst3LastOpenError() << '\n'; return 3; }
    if (argc == 5 && wcscmp(argv[4], L"--editor") == 0) {
        HWND host = CreateWindowExW(0, L"STATIC", L"VST3 editor test",
            WS_OVERLAPPEDWINDOW, 0, 0, 640, 480, nullptr, nullptr,
            GetModuleHandleW(nullptr), nullptr);
        int width = 0, height = 0;
        int opened = host ? ThetisVst3OpenEditor(effect, host, &width, &height) : 0;
        if (opened) {
            MSG message;
            const DWORD until = GetTickCount() + 250;
            while (GetTickCount() < until) {
                while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
                    TranslateMessage(&message);
                    DispatchMessageW(&message);
                }
                Sleep(5);
            }
            ThetisVst3CloseEditor(effect);
        }
        if (host) DestroyWindow(host);
        if (!opened) { ThetisVst3Close(effect); return 7; }
        std::cout << "native_editor=" << width << "x" << height << '\n';
    }
    if (argc == 5 && wcscmp(argv[4], L"--state") == 0) {
        const int size = ThetisVst3SaveState(effect, nullptr, 0);
        if (size < 13 || size > 2 * 1024 * 1024 + 12) {
            std::cerr << "state size invalid: " << size << '\n';
            ThetisVst3Close(effect);
            return 8;
        }
        std::vector<unsigned char> state(size);
        if (ThetisVst3SaveState(effect, state.data(), size) != size ||
            !ThetisVst3LoadState(effect, state.data(), size)) {
            std::cerr << "state roundtrip failed\n";
            ThetisVst3Close(effect);
            return 9;
        }
        std::cout << "state_bytes=" << size << '\n';
    }
    if (argc == 6 && wcscmp(argv[4], L"--state-file") == 0) {
        std::ifstream input(std::filesystem::path(argv[5]), std::ios::binary | std::ios::ate);
        if (!input || input.tellg() < 12 || input.tellg() > 2 * 1024 * 1024 + 12) {
            ThetisVst3Close(effect);
            return 10;
        }
        std::vector<unsigned char> state(static_cast<size_t>(input.tellg()));
        input.seekg(0);
        input.read(reinterpret_cast<char*>(state.data()), state.size());
        if (!input || !ThetisVst3LoadState(effect, state.data(), static_cast<int>(state.size()))) {
            ThetisVst3Close(effect);
            return 11;
        }
    }
    if (argc == 6 && wcscmp(argv[4], L"--export-state") == 0) {
        const int size = ThetisVst3SaveState(effect, nullptr, 0);
        if (size < 13 || size > 2 * 1024 * 1024 + 12) {
            ThetisVst3Close(effect);
            return 12;
        }
        std::vector<unsigned char> state(size);
        if (ThetisVst3SaveState(effect, state.data(), size) != size) {
            ThetisVst3Close(effect);
            return 13;
        }
        std::ofstream output(std::filesystem::path(argv[5]), std::ios::binary | std::ios::trunc);
        output.write(reinterpret_cast<const char*>(state.data()), state.size());
        if (!output) { ThetisVst3Close(effect); return 14; }
        std::cout << "exported_state_bytes=" << size << '\n';
    }
    const int parameterCount = ThetisVst3ParameterCount(effect);
    if (parameterCount > 0) {
        wchar_t title[128] {};
        unsigned int id = 0;
        int steps = 0, flags = 0;
        double value = 0;
        if (ThetisVst3ParameterInfo(effect, 0, title, 128, &id, &steps, &value, &flags) &&
            !ThetisVst3SetParameter(effect, id, value)) {
            std::cerr << "parameter roundtrip failed\n";
            ThetisVst3Close(effect);
            return 6;
        }
    }
    std::vector<double> stereo(2 * frames);
    stereo[0] = 0.25;
    if (ThetisVst3Process(effect, stereo.data(), frames + 1) != 0 || stereo[0] != 0.25) {
        std::cerr << "oversized block did not bypass safely\n";
        ThetisVst3Close(effect);
        return 5;
    }
    double energy = 0;
    for (int block = 0; block < 2000; ++block) {
        for (int i = 0; i < frames; ++i) {
            const auto sample = 0.1 * std::sin(2.0 * 3.141592653589793 * 1000.0 *
                                               (block * frames + i) / 48000.0);
            stereo[2 * i] = sample;
            stereo[2 * i + 1] = sample;
        }
        const auto result = ThetisVst3Process(effect, stereo.data(), frames);
        if (result != 1) { std::cerr << "process failed: " << result << '\n'; ThetisVst3Close(effect); return 4; }
        for (int i = 0; i < frames; ++i) energy += stereo[2 * i] * stereo[2 * i];
    }
    std::cout << "parameters=" << parameterCount
              << " latency_samples=" << ThetisVst3Latency(effect)
              << " output_rms=" << std::sqrt(energy / (2000 * frames)) << '\n';
    ThetisVst3Close(effect);
    return 0;
}

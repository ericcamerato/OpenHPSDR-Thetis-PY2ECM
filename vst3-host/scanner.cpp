#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/utility/stringconvert.h"
#include "pluginterfaces/vst/ivstcomponent.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include <algorithm>
#include <cwctype>
#include <filesystem>
#include <iostream>
#include <set>
#include <string>
#include <vector>
#ifdef _WIN32
#include <windows.h>
#endif

namespace fs = std::filesystem;
using namespace Steinberg;

static std::string clean(std::string value) {
    std::replace(value.begin(), value.end(), '\t', ' ');
    std::replace(value.begin(), value.end(), '\r', ' ');
    std::replace(value.begin(), value.end(), '\n', ' ');
    return value;
}

static std::string utf8(const wchar_t* value) {
    return Vst::StringConvert::convert(wscast(value));
}

static int inspect(const wchar_t* requestedPath) {
    std::string error;
    const auto path = utf8(requestedPath);
    auto module = VST3::Hosting::Module::create(path, error);
    if (!module) {
        std::cout << "FAIL\t" << clean(error) << '\n';
        return 3;
    }
    bool found = false;
    for (const auto& info : module->getFactory().classInfos()) {
        if (info.category() != kVstAudioEffectClass) continue;
        found = true;
        std::cout << "OK\t" << clean(info.name()) << '\t'
                  << clean(info.vendor()) << '\t' << clean(info.version()) << '\t'
                  << clean(info.subCategoriesString()) << '\t' << info.ID().toString()
                  << '\n';
    }
    if (!found) {
        std::cout << "SKIP\tNo VST3 audio effect in this module\n";
        return 4;
    }
    return 0;
}

static void addCustomFolder(const wchar_t* folder, std::set<std::wstring>& paths) {
    std::error_code error;
    const fs::path root(folder);
    if (!fs::is_directory(root, error)) return;
    auto extension = root.extension().wstring();
    std::transform(extension.begin(), extension.end(), extension.begin(), towlower);
    if (extension == L".vst3") { paths.insert(root.wstring()); return; }
    fs::recursive_directory_iterator end;
    for (fs::recursive_directory_iterator it(root, fs::directory_options::skip_permission_denied, error);
         it != end && !error; it.increment(error)) {
        if (it.depth() > 12) { it.disable_recursion_pending(); continue; }
        extension = it->path().extension().wstring();
        std::transform(extension.begin(), extension.end(), extension.begin(), towlower);
        if (extension == L".vst3") {
            paths.insert(it->path().wstring());
            if (it->is_directory(error)) it.disable_recursion_pending();
        }
    }
}

int wmain(int argc, wchar_t** argv) {
    if (argc == 3 && std::wstring(argv[1]) == L"--inspect")
        return inspect(argv[2]);
    if (argc >= 2 && std::wstring(argv[1]) == L"--list") {
        std::set<std::wstring> paths;
        for (const auto& path : VST3::Hosting::Module::getModulePaths())
            paths.insert(fs::u8path(path).wstring());
#ifdef _WIN32
        // Many VST3 installers also use Program Files\VstPlugins, outside
        // the standard Common Files\VST3 location returned by the SDK.
        wchar_t programFiles[32768] {};
        if (GetEnvironmentVariableW(L"ProgramFiles", programFiles, 32768) > 0)
            addCustomFolder((fs::path(programFiles) / L"VstPlugins").c_str(), paths);
#endif
        for (int i = 2; i < argc; ++i) addCustomFolder(argv[i], paths);
        std::set<std::wstring> seenBundles;
        for (const auto& path : paths) {
            fs::path bundle(path);
            while (!bundle.empty()) {
                auto suffix = bundle.extension().wstring();
                std::transform(suffix.begin(), suffix.end(), suffix.begin(), towlower);
                if (suffix == L".vst3") break;
                bundle = bundle.parent_path();
            }
            std::wstring key = bundle.empty() ? path : bundle.wstring();
            std::transform(key.begin(), key.end(), key.begin(), towlower);
            std::replace(key.begin(), key.end(), L'/', L'\\');
            if (seenBundles.insert(key).second) std::cout << utf8(path.c_str()) << '\n';
        }
        return 0;
    }
    std::cerr << "usage: thetis_vst3_scan --list [custom-folder...] | --inspect plugin.vst3\n";
    return 2;
}

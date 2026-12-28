#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/hosting/plugprovider.h"
#include "public.sdk/source/vst/hosting/hostclasses.h"
#include "public.sdk/source/vst/hosting/processdata.h"
#include "public.sdk/source/vst/hosting/parameterchanges.h"
#include "public.sdk/source/common/memorystream.h"
#include "public.sdk/source/vst/utility/stringconvert.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include "pluginterfaces/vst/ivsteditcontroller.h"
#include "pluginterfaces/vst/ivstprocesscontext.h"
#include "pluginterfaces/gui/iplugview.h"
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

namespace {
using namespace Steinberg;
using namespace Steinberg::Vst;

// One main mono/stereo audio bus, with optional sidechains left inactive.
// Construction/destruction must happen outside the audio thread.
thread_local std::string openFailure;
class HostHandler final : public IComponentHandler {
public:
    explicit HostHandler(ParameterChangeTransfer& changes) : changes(changes) {}
    tresult PLUGIN_API beginEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API performEdit(ParamID id, ParamValue value) override {
        changes.addChange(id, value, 0);
        return kResultOk;
    }
    tresult PLUGIN_API endEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API restartComponent(int32) override { return kResultOk; }
private:
    tresult PLUGIN_API queryInterface(const TUID, void**) override { return kNoInterface; }
    uint32 PLUGIN_API addRef() override { return 1000; }
    uint32 PLUGIN_API release() override { return 1000; }
    ParameterChangeTransfer& changes;
};

static void copyTitle(const TChar* source, wchar_t* target, int capacity) {
    if (!target || capacity < 1) return;
    target[0] = 0;
    if (!source) return;
    int i = 0;
    while (i < capacity - 1 && source[i]) {
        target[i] = static_cast<wchar_t>(source[i]);
        ++i;
    }
    target[i] = 0;
}

struct Effect {
    static constexpr uint32_t stateMagic = 0x33545356; // VST3, little endian
    static constexpr int maxStateBytes = 2 * 1024 * 1024;
    struct EditorFrame final : IPlugFrame {
        HWND parent = nullptr;
        IPlugView* view = nullptr;
        tresult PLUGIN_API queryInterface(const TUID iid, void** result) override {
            if (!result) return kInvalidArgument;
            *result = nullptr;
            if (FUnknownPrivate::iidEqual(iid, IPlugFrame::iid) ||
                FUnknownPrivate::iidEqual(iid, FUnknown::iid)) {
                *result = static_cast<IPlugFrame*>(this);
                addRef();
                return kResultTrue;
            }
            return kNoInterface;
        }
        uint32 PLUGIN_API addRef() override { return 1000; }
        uint32 PLUGIN_API release() override { return 1000; }
        tresult PLUGIN_API resizeView(IPlugView* requested, ViewRect* rect) override {
            if (!parent || requested != view || !rect) return kInvalidArgument;
            const int width = rect->right - rect->left;
            const int height = rect->bottom - rect->top;
            if (width < 1 || height < 1 || width > 4096 || height > 4096) return kResultFalse;
            requested->onSize(rect);
            HWND form = GetParent(parent);
            if (form) {
                RECT windowRect {}, clientRect {};
                GetWindowRect(form, &windowRect);
                GetClientRect(form, &clientRect);
                SetWindowPos(form, nullptr, 0, 0,
                    width + (windowRect.right - windowRect.left) - clientRect.right,
                    height + (windowRect.bottom - windowRect.top) - clientRect.bottom,
                    SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
            }
            return kResultTrue;
        }
    } editorFrame;
    IPtr<IPlugView> editorView;
    std::atomic<int> references {1};
    VST3::Hosting::Module::Ptr module;
    IPtr<PlugProvider> provider;
    IPtr<IComponent> component;
    FUnknownPtr<IAudioProcessor> processor;
    IPtr<IEditController> controller;
    ParameterChangeTransfer pendingChanges;
    ParameterChanges blockChanges;
    HostHandler handler {pendingChanges};
    HostProcessData data;
    ProcessContext context {};
    std::vector<float> inL, inR, outL, outR;
    int maxFrames = 0;
    int inputChannels = 0;
    int outputChannels = 0;
    bool active = false;

    ~Effect() {
        if (editorView) {
            editorView->removed();
            editorView->setFrame(nullptr);
        }
        if (controller) controller->setComponentHandler(nullptr);
        if (active) {
            processor->setProcessing(false);
            component->setActive(false);
        }
    }

    void retain() noexcept { references.fetch_add(1, std::memory_order_relaxed); }
    void release() noexcept {
        if (references.fetch_sub(1, std::memory_order_acq_rel) == 1) delete this;
    }

    int openEditor(HWND parent, int* width, int* height) {
        if (!parent || !IsWindow(parent) || !controller || editorView) return 0;
        auto candidate = owned(controller->createView(ViewType::kEditor));
        if (!candidate || candidate->isPlatformTypeSupported(kPlatformTypeHWND) != kResultTrue)
            return 0; // The caller may offer the generic parameter editor.
        ViewRect rect {};
        if (candidate->getSize(&rect) != kResultTrue) return 0;
        const int w = rect.right - rect.left;
        const int h = rect.bottom - rect.top;
        if (w < 1 || h < 1 || w > 4096 || h > 4096) return 0;
        editorFrame.parent = parent;
        editorFrame.view = candidate.get();
        if (candidate->setFrame(&editorFrame) != kResultTrue) {
            editorFrame.parent = nullptr; editorFrame.view = nullptr; return 0;
        }
        if (candidate->attached(parent, kPlatformTypeHWND) != kResultTrue) {
            candidate->setFrame(nullptr);
            editorFrame.parent = nullptr; editorFrame.view = nullptr; return 0;
        }
        editorView = candidate;
        if (width) *width = w;
        if (height) *height = h;
        retain();
        return 1;
    }

    void closeEditor() noexcept {
        if (!editorView) return;
        editorView->removed();
        editorView->setFrame(nullptr);
        editorView = nullptr;
        editorFrame.parent = nullptr;
        editorFrame.view = nullptr;
        release();
    }

    bool open(const wchar_t* path, const wchar_t* classId, double rate, int maxBlock) {
        openFailure.clear();
        if (!path || !classId || !classId[0] || rate < 8000 || rate > 384000 || maxBlock < 1 || maxBlock > 32768) {
            openFailure = "invalid path, class ID, sample rate, or block size"; return false;
        }
        static auto host = owned(new HostApplication());
        PluginContextFactory::instance().setPluginContext(host.get());
        std::string error;
        module = VST3::Hosting::Module::create(StringConvert::convert(wscast(path)), error);
        if (!module) { openFailure = "module could not be loaded: " + error; return false; }
        const auto factory = module->getFactory();
        for (const auto& info : factory.classInfos()) {
            if (info.category() != kVstAudioEffectClass) continue;
            if (info.ID().toString() != StringConvert::convert(wscast(classId))) continue;
            provider = owned(new PlugProvider(factory, info, true));
            component = provider->getComponentPtr();
            if (!component) component = owned(provider->getComponent());
            if (!component) { openFailure = "component creation failed"; continue; }
            processor = component;
            if (!processor || processor->canProcessSampleSize(kSample32) != kResultTrue) {
                openFailure = "effect does not accept 32-bit float audio"; continue;
            }
            controller = provider->getControllerPtr();
            if (!controller) controller = owned(provider->getController());
            if (controller) {
                const auto count = std::max(1, controller->getParameterCount());
                pendingChanges.setMaxParameters(count);
                blockChanges.setMaxParameters(count);
                controller->setComponentHandler(&handler);
            }
            const int inputBuses = component->getBusCount(kAudio, kInput);
            const int outputBuses = component->getBusCount(kAudio, kOutput);
            if (inputBuses < 1 || outputBuses < 1) {
                openFailure = "effect has no main audio input/output bus"; continue;
            }
            BusInfo input {}, output {};
            if (component->getBusInfo(kAudio, kInput, 0, input) != kResultOk ||
                component->getBusInfo(kAudio, kOutput, 0, output) != kResultOk) {
                openFailure = "main audio bus information unavailable"; continue;
            }
            SpeakerArrangement requestedInput = input.channelCount == 1 ? SpeakerArr::kMono : SpeakerArr::kStereo;
            SpeakerArrangement requestedOutput = output.channelCount == 1 ? SpeakerArr::kMono : SpeakerArr::kStereo;
            processor->setBusArrangements(&requestedInput, 1, &requestedOutput, 1);
            component->getBusInfo(kAudio, kInput, 0, input);
            component->getBusInfo(kAudio, kOutput, 0, output);
            inputChannels = input.channelCount;
            outputChannels = output.channelCount;
            if ((inputChannels != 1 && inputChannels != 2) ||
                (outputChannels != 1 && outputChannels != 2)) {
                openFailure = "main bus is neither mono nor stereo"; continue;
            }
            for (int bus = 1; bus < inputBuses; ++bus)
                component->activateBus(kAudio, kInput, bus, false);
            for (int bus = 1; bus < outputBuses; ++bus)
                component->activateBus(kAudio, kOutput, bus, false);
            ProcessSetup setup {kRealtime, kSample32, maxBlock, rate};
            if (processor->setupProcessing(setup) != kResultOk ||
                !data.prepare(*component, 0, kSample32)) {
                openFailure = "process setup or bus buffer preparation failed"; continue;
            }
            inL.resize(maxBlock); inR.resize(maxBlock);
            outL.resize(maxBlock); outR.resize(maxBlock);
            data.setChannelBuffer(kInput, 0, 0, inL.data());
            if (inputChannels == 2) data.setChannelBuffer(kInput, 0, 1, inR.data());
            data.setChannelBuffer(kOutput, 0, 0, outL.data());
            if (outputChannels == 2) data.setChannelBuffer(kOutput, 0, 1, outR.data());
            context.sampleRate = rate;
            data.processContext = &context;
            data.processMode = kRealtime;
            data.inputParameterChanges = &blockChanges;
            if (component->activateBus(kAudio, kInput, 0, true) != kResultOk ||
                component->activateBus(kAudio, kOutput, 0, true) != kResultOk ||
                component->setActive(true) != kResultOk) {
                openFailure = "main bus activation failed"; continue;
            }
            active = true;
            if (processor->setProcessing(true) != kResultOk) {
                openFailure = "effect refused to start processing"; return false;
            }
            maxFrames = maxBlock;
            return true;
        }
        if (openFailure.empty()) openFailure = "matching audio effect class ID not found";
        return false;
    }

    // Returns 1 on processed audio, 0 on bypass, negative on plug-in failure.
    int process(double* interleaved, int frames) noexcept {
        if (!active || !interleaved || frames < 1 || frames > maxFrames) return 0;
        for (int i = 0; i < frames; ++i) {
            inL[i] = static_cast<float>(inputChannels == 1 ?
                0.5 * (interleaved[2 * i] + interleaved[2 * i + 1]) : interleaved[2 * i]);
            inR[i] = static_cast<float>(interleaved[2 * i + 1]);
        }
        data.numSamples = frames;
        blockChanges.clearQueue();
        pendingChanges.transferChangesTo(blockChanges);
        data.inputs[0].silenceFlags = 0;
        data.outputs[0].silenceFlags = 0;
        if (processor->process(data) != kResultOk) return -1;
        for (int i = 0; i < frames; ++i)
            if (!std::isfinite(outL[i]) || (outputChannels == 2 && !std::isfinite(outR[i]))) return -2;
        for (int i = 0; i < frames; ++i) {
            interleaved[2 * i] = outL[i];
            interleaved[2 * i + 1] = outputChannels == 2 ? outR[i] : outL[i];
        }
        return 1;
    }

    int parameterCount() const noexcept { return controller ? controller->getParameterCount() : 0; }

    int parameterInfo(int index, wchar_t* title, int capacity, uint32* id,
                      int* steps, double* normalized, int* flags) noexcept {
        if (!controller || !title || !id || !steps || !normalized || !flags ||
            index < 0 || index >= controller->getParameterCount()) return 0;
        ParameterInfo info {};
        if (controller->getParameterInfo(index, info) != kResultOk) return 0;
        copyTitle(info.title, title, capacity);
        *id = info.id;
        *steps = info.stepCount;
        *normalized = controller->getParamNormalized(info.id);
        *flags = info.flags;
        return 1;
    }

    int setParameter(uint32 id, double normalized) noexcept {
        if (!controller || !std::isfinite(normalized)) return 0;
        normalized = std::clamp(normalized, 0.0, 1.0);
        if (controller->setParamNormalized(id, normalized) != kResultOk) return 0;
        pendingChanges.addChange(id, normalized, 0);
        return 1;
    }

    int parameterText(uint32 id, double normalized, wchar_t* text, int capacity) noexcept {
        if (!controller || !text || capacity < 1) return 0;
        String128 result {};
        if (controller->getParamStringByValue(id, normalized, result) != kResultOk) return 0;
        copyTitle(result, text, capacity);
        return 1;
    }

    int saveState(void* destination, int capacity) {
        if (!component || capacity < 0) return -1;
        MemoryStream componentStream;
        MemoryStream controllerStream;
        component->getState(&componentStream);
        if (controller) controller->getState(&controllerStream);
        const auto compSize = componentStream.getSize();
        const auto ctrlSize = controllerStream.getSize();
        if (compSize < 0 || ctrlSize < 0 ||
            compSize + ctrlSize > maxStateBytes || compSize + ctrlSize == 0) return -1;
        const int total = 12 + static_cast<int>(compSize + ctrlSize);
        if (!destination || capacity < total) return total;
        auto* output = static_cast<uint8_t*>(destination);
        const uint32_t header[] = {stateMagic, static_cast<uint32_t>(compSize),
                                   static_cast<uint32_t>(ctrlSize)};
        std::memcpy(output, header, sizeof(header));
        if (compSize) std::memcpy(output + 12, componentStream.getData(), static_cast<size_t>(compSize));
        if (ctrlSize) std::memcpy(output + 12 + compSize, controllerStream.getData(),
                                  static_cast<size_t>(ctrlSize));
        return total;
    }

    int loadState(const void* source, int length) {
        if (!component || !source || length < 12 || length > maxStateBytes + 12) return 0;
        uint32_t header[3] {};
        std::memcpy(header, source, sizeof(header));
        if (header[0] != stateMagic || header[1] > maxStateBytes ||
            header[2] > maxStateBytes || header[1] + header[2] != static_cast<uint32_t>(length - 12))
            return 0;
        auto* payload = static_cast<const uint8_t*>(source) + 12;
        pendingChanges.removeChanges();
        blockChanges.clearQueue();
        if (header[1]) {
            MemoryStream componentStream(const_cast<uint8_t*>(payload), header[1]);
            if (component->setState(&componentStream) != kResultOk) return 0;
            if (controller) {
                componentStream.seek(0, IBStream::kIBSeekSet, nullptr);
                controller->setComponentState(&componentStream);
            }
        }
        if (controller && header[2]) {
            MemoryStream controllerStream(const_cast<uint8_t*>(payload + header[1]), header[2]);
            controller->setState(&controllerStream);
        }
        return 1;
    }
};
}

extern "C" {
__declspec(dllexport) void* __cdecl ThetisVst3Open(const wchar_t* path, const wchar_t* classId, double rate, int maxBlock) noexcept {
    try {
        auto effect = std::make_unique<Effect>();
        return effect->open(path, classId, rate, maxBlock) ? effect.release() : nullptr;
    } catch (...) { openFailure = "exception while initializing effect"; return nullptr; }
}
__declspec(dllexport) const char* __cdecl ThetisVst3LastOpenError() noexcept { return openFailure.c_str(); }
__declspec(dllexport) int __cdecl ThetisVst3Process(void* instance, double* stereo, int frames) noexcept {
    if (!instance) return 0;
    try { return static_cast<Effect*>(instance)->process(stereo, frames); }
    catch (...) { return -3; }
}
__declspec(dllexport) int __cdecl ThetisVst3Latency(void* instance) noexcept {
    if (!instance) return -1;
    try { return static_cast<int>(static_cast<Effect*>(instance)->processor->getLatencySamples()); }
    catch (...) { return -1; }
}
__declspec(dllexport) void __cdecl ThetisVst3Close(void* instance) noexcept {
    try { if (instance) static_cast<Effect*>(instance)->release(); } catch (...) {}
}
__declspec(dllexport) int __cdecl ThetisVst3OpenEditor(void* instance, void* parent,
    int* width, int* height) noexcept {
    try { return instance ? static_cast<Effect*>(instance)->openEditor(
        static_cast<HWND>(parent), width, height) : 0; }
    catch (...) { return 0; }
}
__declspec(dllexport) void __cdecl ThetisVst3CloseEditor(void* instance) noexcept {
    try { if (instance) static_cast<Effect*>(instance)->closeEditor(); } catch (...) {}
}
__declspec(dllexport) int __cdecl ThetisVst3ParameterCount(void* instance) noexcept {
    try { return instance ? static_cast<Effect*>(instance)->parameterCount() : 0; }
    catch (...) { return 0; }
}
__declspec(dllexport) int __cdecl ThetisVst3ParameterInfo(void* instance, int index,
    wchar_t* title, int capacity, uint32_t* id, int* steps, double* normalized, int* flags) noexcept {
    try { return instance ? static_cast<Effect*>(instance)->parameterInfo(
        index, title, capacity, id, steps, normalized, flags) : 0; }
    catch (...) { return 0; }
}
__declspec(dllexport) int __cdecl ThetisVst3SetParameter(void* instance, uint32_t id, double value) noexcept {
    try { return instance ? static_cast<Effect*>(instance)->setParameter(id, value) : 0; }
    catch (...) { return 0; }
}
__declspec(dllexport) int __cdecl ThetisVst3ParameterText(void* instance, uint32_t id,
    double value, wchar_t* text, int capacity) noexcept {
    try { return instance ? static_cast<Effect*>(instance)->parameterText(id, value, text, capacity) : 0; }
    catch (...) { return 0; }
}
__declspec(dllexport) int __cdecl ThetisVst3SaveState(void* instance,
    void* destination, int capacity) noexcept {
    try { return instance ? static_cast<Effect*>(instance)->saveState(destination, capacity) : -1; }
    catch (...) { return -1; }
}
__declspec(dllexport) int __cdecl ThetisVst3LoadState(void* instance,
    const void* source, int length) noexcept {
    try { return instance ? static_cast<Effect*>(instance)->loadState(source, length) : 0; }
    catch (...) { return 0; }
}
}

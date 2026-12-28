#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/hosting/plugprovider.h"
#include "public.sdk/source/vst/hosting/hostclasses.h"
#include "public.sdk/source/vst/hosting/processdata.h"
#include "public.sdk/source/vst/utility/stringconvert.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include <cmath>
#include <chrono>
#include <iostream>
#include <memory>
#include <cstdlib>

using namespace Steinberg;
using namespace Steinberg::Vst;

int wmain(int argc, wchar_t** argv) {
    if (argc < 2 || argc > 3) {
        std::cerr << "usage: thetis_vst3_probe plugin.vst3 [blocks: 1..100000]\n";
        return 2;
    }
    const int blocks = argc == 3 ? _wtoi(argv[2]) : 20;
    if (blocks < 1 || blocks > 100000) return 2;
    auto context = owned(new HostApplication());
    PluginContextFactory::instance().setPluginContext(context.get());
    const auto path = StringConvert::convert(wscast(argv[1]));
    std::string error;
    auto module = VST3::Hosting::Module::create(path, error);
    if (!module) {
        std::cerr << "module load failed: " << error << '\n';
        return 3;
    }
    auto factory = module->getFactory();
    for (const auto& info : factory.classInfos()) {
        if (info.category() != kVstAudioEffectClass) continue;
        std::cout << "effect: " << info.name() << '\n';
        auto provider = owned(new PlugProvider(factory, info, true));
        auto component = provider->getComponentPtr();
        if (!component) component = owned(provider->getComponent());
        if (!component) continue;
        FUnknownPtr<IAudioProcessor> processor = component;
        if (!processor || processor->canProcessSampleSize(kSample32) != kResultTrue) continue;
        constexpr int frames = 256;
        constexpr double sampleRate = 48000.0;
        ProcessSetup setup {kRealtime, kSample32, frames, sampleRate};
        if (processor->setupProcessing(setup) != kResultOk) continue;
        HostProcessData data;
        if (!data.prepare(*component, frames, kSample32)) continue;
        if (data.numInputs < 1 || data.numOutputs < 1 ||
            data.inputs[0].numChannels < 1 || data.outputs[0].numChannels < 1) continue;
        for (int bus = 0; bus < data.numInputs; ++bus) component->activateBus(kAudio, kInput, bus, true);
        for (int bus = 0; bus < data.numOutputs; ++bus) component->activateBus(kAudio, kOutput, bus, true);
        if (component->setActive(true) != kResultOk) continue;
        if (processor->setProcessing(true) != kResultOk) { component->setActive(false); continue; }
        double inputEnergy = 0, outputEnergy = 0;
        const auto started = std::chrono::steady_clock::now();
        for (int block = 0; block < blocks; ++block) {
            for (int bus = 0; bus < data.numInputs; ++bus)
                for (int channel = 0; channel < data.inputs[bus].numChannels; ++channel)
                    for (int i = 0; i < frames; ++i) {
                        const auto v = static_cast<float>(0.1 * std::sin(2 * 3.141592653589793 * 1000 * (block * frames + i) / sampleRate));
                        data.inputs[bus].channelBuffers32[channel][i] = v;
                        if (bus == 0 && channel == 0) inputEnergy += v * v;
                    }
            data.numSamples = frames;
            if (processor->process(data) != kResultOk) {
                std::cerr << "process failed at block " << block << '\n';
                processor->setProcessing(false); component->setActive(false);
                return 4;
            }
            for (int i = 0; i < frames; ++i) {
                const auto v = data.outputs[0].channelBuffers32[0][i];
                if (!std::isfinite(v)) {
                    std::cerr << "non-finite audio output\n";
                    processor->setProcessing(false); component->setActive(false);
                    return 5;
                }
                outputEnergy += v * v;
            }
        }
        const auto elapsed = std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count();
        std::cout << "latency_samples=" << processor->getLatencySamples()
                  << " input_rms=" << std::sqrt(inputEnergy / (blocks * frames))
                  << " output_rms=" << std::sqrt(outputEnergy / (blocks * frames))
                  << " blocks=" << blocks << " wall_ms=" << elapsed * 1000.0
                  << " processing_ms_per_block=" << elapsed * 1000.0 / blocks << '\n';
        processor->setProcessing(false);
        component->setActive(false);
        return 0;
    }
    std::cerr << "no compatible audio effect in module\n";
    return 6;
}

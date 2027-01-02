// wiina-vst : ouvre la fenêtre d'un plugin VST3, puis mesure ce qu'il fait au son.
//
//   wiina-vst.exe <plugin.vst3> <dossier du profil> [ancien état] [--devant] [--sans-fenetre]
//
// wiina ne charge jamais de plugin lui-même : un plugin qui plante n'emporte que ce programme. Le profil contient
// etat.bin (les réglages du plugin) et sa réponse à une impulsion, que mpv applique ensuite, dans des fichiers
// correction-<fréquence>-<retard à rattraper, en échantillons>-<plus grande amplification, en millièmes>.wav.
// Cela ne vaut que pour un effet fixe. Chaque mesure est donc comparée au vrai plugin, et refusée si elle s'en écarte.
//
// Tant que la fenêtre est ouverte, chaque changement est mesuré aussitôt, en plus simple, pour qu'on l'entende.
//
// Réponses, une par ligne sur la sortie standard : « wiina:fenetre », « wiina:apercu <dossier> », « wiina:mesure », puis
// « wiina:ok <nom> » ou « wiina:erreur <code> ». Écrire un « f » sur l'entrée standard ferme la fenêtre du plugin. Fermer l'entrée standard arrête le programme : c'est l'annulation, ou la fin de wiina.

#include "public.sdk/source/vst/hosting/eventlist.h"
#include "public.sdk/source/vst/hosting/hostclasses.h"
#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/hosting/parameterchanges.h"
#include "public.sdk/source/vst/hosting/plugprovider.h"
#include "public.sdk/source/vst/hosting/processdata.h"
#include "public.sdk/source/common/memorystream.h"
#include "pluginterfaces/gui/iplugview.h"
#include "pluginterfaces/gui/iplugviewcontentscalesupport.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include "pluginterfaces/vst/ivsteditcontroller.h"
#include "pluginterfaces/vst/ivstprocesscontext.h"

#include <windows.h>
#include <shellapi.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <complex>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <random>
#include <string>
#include <thread>
#include <vector>

using namespace Steinberg;
using namespace Steinberg::Vst;

namespace Steinberg {
DEF_CLASS_IID(IPlugFrame)
DEF_CLASS_IID(IPlugViewContentScaleSupport)
}

namespace {

constexpr int Block = 512;
constexpr double ResponseSeconds = 3;      // au-delà, une réverbération serait coupée, et la comparaison le verrait
constexpr double MaxError = 0.0056;        // -45 dB
const int Rates[] = {44100, 48000, 88200, 96000, 176400, 192000};

std::atomic<bool> finishAsked{false};

struct Stereo
{
    std::vector<float> left, right;
    explicit Stereo(size_t length = 0) : left(length), right(length) {}
    size_t size() const { return left.size(); }
};

void Say(const std::string& line)
{
    std::string text = "wiina:" + line + "\n";
    DWORD written;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), text.data(), (DWORD)text.size(), &written, nullptr);
}

// Pas de déchargement en règle : certains plugins y plantent, alors que tout est déjà écrit.
[[noreturn]] void Quit(int code)
{
    TerminateProcess(GetCurrentProcess(), code);
    std::abort();
}

[[noreturn]] void Fail(const char* code)
{
    Say(std::string("erreur ") + code);
    Quit(1);
}

std::string Utf8(const std::wstring& text)
{
    int length = WideCharToMultiByte(CP_UTF8, 0, text.data(), (int)text.size(), nullptr, 0, nullptr, nullptr);
    std::string result(length, 0);
    WideCharToMultiByte(CP_UTF8, 0, text.data(), (int)text.size(), result.data(), length, nullptr, nullptr);
    return result;
}

std::wstring Wide(const std::string& text)
{
    int length = MultiByteToWideChar(CP_UTF8, 0, text.data(), (int)text.size(), nullptr, 0);
    std::wstring result(length, 0);
    MultiByteToWideChar(CP_UTF8, 0, text.data(), (int)text.size(), result.data(), length);
    return result;
}

void WriteAll(const std::wstring& path, const std::vector<char>& data)
{
    FILE* file = _wfopen(path.c_str(), L"wb");
    if (!file) Fail("fichier");
    bool done = fwrite(data.data(), 1, data.size(), file) == data.size();
    if (fclose(file) != 0 || !done) Fail("fichier");
}

std::vector<char> ReadAll(const std::wstring& path)
{
    std::vector<char> data;
    FILE* file = _wfopen(path.c_str(), L"rb");
    if (!file) return data;
    char part[65536];
    for (size_t n; (n = fread(part, 1, sizeof part, file)) > 0;) data.insert(data.end(), part, part + n);
    fclose(file);
    return data;
}

/// Laisse vivre les fenêtres et les minuteries du plugin. Pas plus de 15 ms : un plugin lent à se dessiner, avec une
/// minuterie rapide, n'en finirait jamais.
void PumpMessages()
{
    ULONGLONG end = GetTickCount64() + 15;
    MSG message;
    while (GetTickCount64() <= end && PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
    {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
}

void Pump(int milliseconds)
{
    ULONGLONG end = GetTickCount64() + milliseconds;
    do
    {
        PumpMessages();
        MsgWaitForMultipleObjects(0, nullptr, FALSE, 5, QS_ALLINPUT);
    } while (GetTickCount64() < end);
    PumpMessages();
}

/// Reçoit les réglages changés dans la fenêtre du plugin ; le fil du son les lui transmet.
class Edits : public IComponentHandler
{
public:
    tresult PLUGIN_API beginEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API endEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API restartComponent(int32) override { return kResultOk; }   // tout est relu avant la mesure
    tresult PLUGIN_API performEdit(ParamID id, ParamValue value) override
    {
        std::lock_guard<std::mutex> guard(_lock);
        _waiting.emplace_back(id, value);
        return kResultOk;
    }

    void MoveTo(ParameterChanges& changes)
    {
        std::lock_guard<std::mutex> guard(_lock);
        for (auto& edit : _waiting)
        {
            int32 index = 0, point = 0;
            if (auto* queue = changes.addParameterData(edit.first, index)) queue->addPoint(0, edit.second, point);
        }
        _waiting.clear();
    }

    tresult PLUGIN_API queryInterface(const TUID iid, void** obj) override
    {
        QUERY_INTERFACE(iid, obj, FUnknown::iid, IComponentHandler)
        QUERY_INTERFACE(iid, obj, IComponentHandler::iid, IComponentHandler)
        *obj = nullptr;
        return kNoInterface;
    }
    uint32 PLUGIN_API addRef() override { return 1000; }
    uint32 PLUGIN_API release() override { return 1000; }

private:
    std::mutex _lock;
    std::vector<std::pair<ParamID, ParamValue>> _waiting;
};

class Plugin
{
public:
    std::string name;

    void Load(const std::string& path)
    {
        std::string error;
        _module = VST3::Hosting::Module::create(path, error);
        if (!_module) Fail("chargement");
        PluginContextFactory::instance().setPluginContext(new HostApplication);

        auto factory = _module->getFactory();
        bool instrument = false;
        auto classes = factory.classInfos();
        // Plusieurs effets dans un même fichier : de préférence celui qui porte son nom.
        std::string title = path.substr(path.find_last_of("\\/") + 1);
        title = title.substr(0, title.rfind('.'));
        std::stable_partition(classes.begin(), classes.end(), [&](auto& info) { return info.name() == title; });
        for (auto& info : classes)
        {
            if (info.category() != kVstAudioEffectClass) continue;
            auto kinds = info.subCategories();
            if (std::find(kinds.begin(), kinds.end(), "Instrument") != kinds.end())
            {
                instrument = true;
                continue;
            }
            _provider = owned(new PlugProvider(factory, info, true));
            name = info.name();
            break;
        }
        if (!_provider) Fail(instrument ? "instrument" : "chargement");
        if (!_provider->initialize()) Fail("chargement");

        _component = owned(_provider->getComponent());
        _controller = owned(_provider->getController());
        _processor = FUnknownPtr<IAudioProcessor>(_component);
        if (!_component || !_processor) Fail("chargement");
        if (_component->getBusCount(kAudio, kInput) < 1) Fail("instrument");
        if (_component->getBusCount(kAudio, kOutput) < 1) Fail("stereo");
        if (_controller) _controller->setComponentHandler(&_edits);

        std::vector<SpeakerArrangement> in(_component->getBusCount(kAudio, kInput)), out(_component->getBusCount(kAudio, kOutput));
        for (size_t i = 0; i < in.size(); i++) _processor->getBusArrangement(kInput, (int32)i, in[i]);
        for (size_t i = 0; i < out.size(); i++) _processor->getBusArrangement(kOutput, (int32)i, out[i]);
        in[0] = out[0] = SpeakerArr::kStereo;
        _processor->setBusArrangements(in.data(), (int32)in.size(), out.data(), (int32)out.size());
        for (auto direction : {kInput, kOutput})
        {
            BusInfo bus{};
            if (_component->getBusInfo(kAudio, direction, 0, bus) != kResultOk || bus.channelCount != 2) Fail("stereo");
            _component->activateBus(kAudio, direction, 0, true);
        }
    }

    // ---- Réglages enregistrés : longueur et état du plugin, puis longueur et état de sa fenêtre ----

    void Restore(const std::vector<char>& saved)
    {
        std::vector<char> component, controller;
        size_t position = 0;
        auto next = [&](std::vector<char>& part) {
            uint32_t length;
            if (saved.size() - position < sizeof length) return;
            memcpy(&length, saved.data() + position, sizeof length);
            position += sizeof length;
            if (saved.size() - position < length) { position = saved.size(); return; }
            part.assign(saved.begin() + position, saved.begin() + position + length);
            position += length;
        };
        next(component);
        next(controller);

        if (component.empty())
        {
            MemoryStream current;
            if (_controller && _component->getState(&current) == kResultOk)
            {
                current.seek(0, IBStream::kIBSeekSet, nullptr);
                _controller->setComponentState(&current);
            }
            return;
        }
        MemoryStream state(component.data(), (TSize)component.size());
        _component->setState(&state);
        if (!_controller) return;
        state.seek(0, IBStream::kIBSeekSet, nullptr);
        _controller->setComponentState(&state);
        if (controller.empty()) return;
        MemoryStream window(controller.data(), (TSize)controller.size());
        _controller->setState(&window);
    }

    std::vector<char> Save()
    {
        std::vector<char> result;
        auto add = [&](MemoryStream& stream, bool valid) {
            uint32_t length = valid ? (uint32_t)stream.getSize() : 0;
            result.insert(result.end(), (char*)&length, (char*)&length + sizeof length);
            if (length) result.insert(result.end(), stream.getData(), stream.getData() + length);
        };
        MemoryStream component, controller;
        add(component, _component->getState(&component) == kResultOk);
        add(controller, _controller && _controller->getState(&controller) == kResultOk);
        return result;
    }

    // ---- Son ----

    /// Prépare le plugin à cette fréquence ; false s'il la refuse.
    bool Start(int rate)
    {
        _data.unprepare();
        ProcessSetup setup{kRealtime, kSample32, Block, (SampleRate)rate};   // hors temps réel, Headphone Lab se désactive
        if (_processor->setupProcessing(setup) != kResultOk) return false;
        if (_component->setActive(true) != kResultOk) return false;
        _data.prepare(*_component, Block, kSample32);
        if (_data.numInputs < 1 || _data.numOutputs < 1) Fail("stereo");
        _data.processMode = kRealtime;
        _context = {};
        _context.sampleRate = rate;
        _context.tempo = 120;
        _context.state = ProcessContext::kPlaying | ProcessContext::kTempoValid;
        _data.processContext = &_context;
        _processor->setProcessing(true);
        return true;
    }

    void Stop()
    {
        _processor->setProcessing(false);
        _component->setActive(false);
    }

    uint32 Latency() const { return _processor->getLatencySamples(); }

    /// Fait passer un bloc ; sans source, du silence.
    void Process(const Stereo* input, Stereo* output, size_t position)
    {
        for (int32 bus = 0; bus < _data.numInputs; bus++)
            for (int32 channel = 0; channel < _data.inputs[bus].numChannels; channel++)
                if (auto* buffer = _data.inputs[bus].channelBuffers32[channel]) memset(buffer, 0, Block * sizeof(float));
        for (int32 bus = 0; bus < _data.numOutputs; bus++)
            for (int32 channel = 0; channel < _data.outputs[bus].numChannels; channel++)
                if (auto* buffer = _data.outputs[bus].channelBuffers32[channel]) memset(buffer, 0, Block * sizeof(float));

        size_t count = input ? std::min((size_t)Block, input->size() - position) : 0;
        if (count)
        {
            memcpy(_data.inputs[0].channelBuffers32[0], input->left.data() + position, count * sizeof(float));
            memcpy(_data.inputs[0].channelBuffers32[1], input->right.data() + position, count * sizeof(float));
        }
        for (int32 bus = 0; bus < _data.numInputs; bus++) _data.inputs[bus].silenceFlags = 0;
        for (int32 bus = 0; bus < _data.numOutputs; bus++) _data.outputs[bus].silenceFlags = 0;

        ParameterChanges changes, reported;
        EventList events, sent;
        _edits.MoveTo(changes);
        _data.numSamples = Block;
        _data.inputParameterChanges = &changes;
        _data.outputParameterChanges = &reported;
        _data.inputEvents = &events;
        _data.outputEvents = &sent;
        _processor->process(_data);
        _context.projectTimeSamples += Block;
        _context.continousTimeSamples += Block;

        if (!output) return;
        memcpy(output->left.data() + position, _data.outputs[0].channelBuffers32[0], count * sizeof(float));
        memcpy(output->right.data() + position, _data.outputs[0].channelBuffers32[1], count * sizeof(float));
    }

    Stereo Run(const Stereo& input)
    {
        Stereo output(input.size());
        for (size_t position = 0; position < input.size(); position += Block) Process(&input, &output, position);
        return output;
    }

    IPlugView* CreateView() { return _controller ? _controller->createView(ViewType::kEditor) : nullptr; }

private:
    VST3::Hosting::Module::Ptr _module;
    IPtr<PlugProvider> _provider;
    IPtr<IComponent> _component;
    IPtr<IEditController> _controller;
    FUnknownPtr<IAudioProcessor> _processor{nullptr};
    HostProcessData _data;
    ProcessContext _context{};
    Edits _edits;
};

/// Exécute un travail sur le fil du son, pendant que celui-ci continue de servir la fenêtre du plugin.
template <typename Work>
void OnAudioThread(Work work)
{
    std::atomic<bool> done{false};
    std::thread audio([&] { work(); done = true; });
    while (!done) Pump(5);
    audio.join();
}

// ---- Fenêtre du plugin ----

class Frame : public IPlugFrame
{
public:
    HWND window = nullptr;
    IPlugView* view = nullptr;
    bool closed = false;
    bool resizing = false;

    tresult PLUGIN_API resizeView(IPlugView* target, ViewRect* size) override
    {
        if (!size || target != view) return kInvalidArgument;
        Resize(size->getWidth(), size->getHeight());
        ViewRect now(0, 0, size->getWidth(), size->getHeight());
        view->onSize(&now);
        return kResultTrue;
    }

    void Resize(int width, int height)
    {
        RECT rect{0, 0, width, height};
        AdjustWindowRectExForDpi(&rect, (DWORD)GetWindowLongPtrW(window, GWL_STYLE), FALSE, (DWORD)GetWindowLongPtrW(window, GWL_EXSTYLE), GetDpiForWindow(window));
        bool before = resizing;
        resizing = true;
        SetWindowPos(window, nullptr, 0, 0, rect.right - rect.left, rect.bottom - rect.top, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        resizing = before;
    }

    void Scale()
    {
        FUnknownPtr<IPlugViewContentScaleSupport> scale(view);
        if (scale) scale->setContentScaleFactor(GetDpiForWindow(window) / 96.f);
    }

    static LRESULT CALLBACK Procedure(HWND window, UINT message, WPARAM wParam, LPARAM lParam)
    {
        auto* self = (Frame*)GetWindowLongPtrW(window, GWLP_USERDATA);
        if (self && self->view) switch (message)
        {
            case WM_CLOSE:
                self->closed = true;   // la boucle la fermera, hors d'un appel du plugin
                return 0;

            case WM_ERASEBKGND:
                return 1;

            case WM_DPICHANGED:
            {
                auto* rect = (RECT*)lParam;
                self->resizing = true;
                SetWindowPos(window, nullptr, rect->left, rect->top, rect->right - rect->left, rect->bottom - rect->top, SWP_NOZORDER | SWP_NOACTIVATE);
                self->resizing = false;
                self->Scale();
                ViewRect size;
                if (self->view->getSize(&size) == kResultTrue) self->Resize(size.getWidth(), size.getHeight());
                return 0;
            }

            case WM_SIZE:
                if (!self->resizing && wParam != SIZE_MINIMIZED && self->view->canResize() == kResultTrue)
                {
                    ViewRect size(0, 0, LOWORD(lParam), HIWORD(lParam));
                    ViewRect allowed = size;
                    self->view->checkSizeConstraint(&allowed);
                    if (allowed.getWidth() != size.getWidth() || allowed.getHeight() != size.getHeight())
                        self->Resize(allowed.getWidth(), allowed.getHeight());
                    ViewRect now(0, 0, allowed.getWidth(), allowed.getHeight());
                    self->view->onSize(&now);
                }
                return 0;
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    tresult PLUGIN_API queryInterface(const TUID iid, void** obj) override
    {
        QUERY_INTERFACE(iid, obj, FUnknown::iid, IPlugFrame)
        QUERY_INTERFACE(iid, obj, IPlugFrame::iid, IPlugFrame)
        *obj = nullptr;
        return kNoInterface;
    }
    uint32 PLUGIN_API addRef() override { return 1000; }
    uint32 PLUGIN_API release() override { return 1000; }
};

// ---- Mesure ----

/// Bruit proche de la musique : surtout des graves, des attaques, deux voies en partie différentes.
Stereo Music(int rate, double level)
{
    std::mt19937 random(1);
    std::normal_distribution<double> noise;
    Stereo result((size_t)(rate * 1.5));
    double state[3][3] = {}, peak = 0;
    for (size_t i = 0; i < result.size(); i++)
    {
        double pink[3];
        for (int k = 0; k < 3; k++)
        {
            double white = noise(random);
            state[k][0] = .997 * state[k][0] + white * .099;
            state[k][1] = .963 * state[k][1] + white * .2965;
            state[k][2] = .57 * state[k][2] + white * 1.0526;
            pink[k] = state[k][0] + state[k][1] + state[k][2] + white * .1848;
        }
        double envelope = std::exp(-3 * std::fmod(2. * i / rate, 1.));
        result.left[i] = (float)((pink[2] + .6 * pink[0]) * envelope);
        result.right[i] = (float)((pink[2] + .6 * pink[1]) * envelope);
        peak = std::max({peak, (double)std::fabs(result.left[i]), (double)std::fabs(result.right[i])});
    }
    for (auto* channel : {&result.left, &result.right})
        for (auto& x : *channel) x = (float)(x / peak * level);
    return result;
}

struct Response
{
    Stereo from[2];   // ce que devient une impulsion à gauche, puis à droite
    size_t length = 0;
};

double Energy(const Response& r, size_t i)
{
    double sum = 0;
    for (auto& side : r.from) sum += (double)side.left[i] * side.left[i] + (double)side.right[i] * side.right[i];
    return sum;
}

/// Écart entre le vrai plugin et la mesure, relevé en 2000 instants : 0 s'ils sont identiques.
double Compare(const Response& r, const Stereo& input, const Stereo& output)
{
    std::mt19937 random(2);
    double error = 0, total = 0;
    for (int n = 0; n < 2000; n++)
    {
        size_t t = random() % input.size(), count = std::min(r.length, t + 1);
        for (int side = 0; side < 2; side++)
        {
            const float* a = side ? r.from[0].right.data() : r.from[0].left.data();
            const float* b = side ? r.from[1].right.data() : r.from[1].left.data();
            const float *left = input.left.data() + t, *right = input.right.data() + t;
            double sum = 0;
            for (size_t k = 0; k < count; k++) sum += (double)a[k] * left[-(ptrdiff_t)k] + (double)b[k] * right[-(ptrdiff_t)k];
            double real = side ? output.right[t] : output.left[t];
            error += (real - sum) * (real - sum);
            total += real * real;
        }
    }
    return total > 0 ? std::sqrt(error / total) : 1;
}

void WriteResponse(const std::wstring& path, const Response& r, size_t first, int rate)
{
    std::vector<char> data;
    auto add = [&](const void* bytes, size_t length) { data.insert(data.end(), (const char*)bytes, (const char*)bytes + length); };
    auto add32 = [&](uint32_t x) { add(&x, 4); };
    auto add16 = [&](uint16_t x) { add(&x, 2); };
    uint32_t bytes = (uint32_t)(r.length - first) * 16;
    add("RIFF", 4); add32(36 + bytes);
    add("WAVEfmt ", 8); add32(16); add16(3); add16(4); add32(rate); add32(rate * 16); add16(16); add16(32);
    add("data", 4); add32(bytes);
    for (size_t i = first; i < r.length; i++)
    {
        float samples[] = {r.from[0].left[i], r.from[0].right[i], r.from[1].left[i], r.from[1].right[i]};
        add(samples, sizeof samples);
    }
    WriteAll(path, data);
}

/// Ce que le plugin peut amplifier de plus, toutes fréquences confondues, deux voies identiques comprises.
double LargestGain(const Response& r, int rate)
{
    const double pi = 3.14159265358979323846;
    double largest = 0;
    for (int n = 0; n < 300; n++)
    {
        double step = -2 * pi * 20 * std::pow(rate * .49 / 20, n / 299.) / rate;
        const std::complex<double> turn(std::cos(step), std::sin(step));
        const std::vector<float>* paths[] = {&r.from[0].left, &r.from[1].left, &r.from[0].right, &r.from[1].right};
        double gain[4];
        for (int p = 0; p < 4; p++)
        {
            std::complex<double> sum = 0;
            for (size_t i = r.length; i-- > 0;) sum = sum * turn + (double)(*paths[p])[i];
            gain[p] = std::abs(sum);
        }
        largest = std::max({largest, gain[0] + gain[1], gain[2] + gain[3]});
    }
    return largest;
}

/// Coupe la fin, inaudible : mpv a d'autant moins de calculs à faire. False si le plugin ne laisse rien passer.
bool Trim(Response& response)
{
    double total = 0, rest = 0;
    size_t end = response.from[0].size();
    for (size_t i = 0; i < end; i++) total += Energy(response, i);
    if (!std::isfinite(total) || total < 1e-8) return false;
    for (; end > 1; end--)
        if ((rest += Energy(response, end - 1)) > total * 1e-9) break;
    response.length = end;
    return true;
}

void Save(const std::wstring& folder, const Response& response, int rate, uint32 latency)
{
    // Le retard annoncé par le plugin décalerait le son de l'image. On l'enlève de la mesure, sauf si le plugin s'en
    // sert (phase linéaire) : c'est alors wiina qui le rattrape.
    double before = 0, total = 0;
    size_t first = std::min((size_t)latency, response.length - 1), delay = 0;
    for (size_t i = 0; i < response.length; i++)
    {
        double energy = Energy(response, i);
        total += energy;
        if (i < first) before += energy;
    }
    if (before > total * 1e-9)
    {
        delay = first;
        first = 0;
    }
    WriteResponse(folder + L"\\correction-" + std::to_wstring(rate) + L"-" + std::to_wstring(delay) + L"-"
                      + std::to_wstring((int)std::ceil(LargestGain(response, rate) * 1000)) + L".wav",
                  response, first, rate);
}

Response RunImpulses(Plugin& plugin, int rate, double seconds, float level)
{
    Response response;
    for (int side = 0; side < 2; side++)
    {
        Stereo impulse((size_t)(rate * seconds));
        (side ? impulse.right : impulse.left)[0] = level;
        response.from[side] = plugin.Run(impulse);
        for (auto* channel : {&response.from[side].left, &response.from[side].right})
            for (auto& x : *channel) x /= level;
    }
    return response;
}

/// Le son n'est pas retombé à la fin de la mesure.
bool HasLongTail(const Response& response)
{
    double total = 0, rest = 0;
    size_t size = response.from[0].size();
    for (size_t i = 0; i < size; i++)
    {
        double energy = Energy(response, i);
        total += energy;
        if (i + 2048 >= size) rest += energy;
    }
    return rest > total * 1e-7;
}

/// Le plugin fait-il la même chose dans les deux mesures ?
bool Same(const Response& a, const Response& b)
{
    if (a.from[0].size() != b.from[0].size()) return false;
    double difference = 0, total = 0;
    for (int side = 0; side < 2; side++)
        for (size_t i = 0; i < a.from[side].size(); i++)
        {
            double left = (double)a.from[side].left[i] - b.from[side].left[i], right = (double)a.from[side].right[i] - b.from[side].right[i];
            difference += left * left + right * right;
            total += (double)a.from[side].left[i] * a.from[side].left[i] + (double)a.from[side].right[i] * a.from[side].right[i];
        }
    return difference <= total * 1e-6;
}

/// Mesure le plugin à cette fréquence et enregistre le résultat ; false si le plugin la refuse.
bool Measure(Plugin& plugin, int rate, const std::wstring& folder)
{
    if (!plugin.Start(rate)) return false;

    Response response;
    Stereo loud = Music(rate, .5), quiet = Music(rate, .03), loudOut, quietOut;
    OnAudioThread([&] {
        // Les réglages glissent vers leur valeur, et de gros filtres se chargent en arrière-plan.
        for (int i = 0; i < 100; i++) { plugin.Process(nullptr, nullptr, 0); Sleep(10); }

        response = RunImpulses(plugin, rate, ResponseSeconds, .25f);
        loudOut = plugin.Run(loud);
        Stereo silence((size_t)(rate * ResponseSeconds));
        plugin.Run(silence);
        quietOut = plugin.Run(quiet);
    });
    uint32 latency = plugin.Latency();
    plugin.Stop();

    if (!Trim(response)) Fail("muet");

    double error = std::max(Compare(response, loud, loudOut), Compare(response, quiet, quietOut));
    if (getenv("WIINA_VST_DEBUG"))
        fprintf(stderr, "%d Hz : ecart %.1f dB, longueur %.1f ms, retard %u\n", rate, 20 * std::log10(error + 1e-12), 1000. * response.length / rate, latency);
    if (!(error <= MaxError)) Fail("variable");

    Save(folder, response, rate, latency);
    return true;
}

/// Montre la fenêtre du plugin jusqu'à ce que l'utilisateur la ferme. Certains plugins n'en ont pas.
void ShowEditor(Plugin& plugin, bool inFront, const std::wstring& folder)
{
    IPtr<IPlugView> view = owned(plugin.CreateView());
    if (!view || view->isPlatformTypeSupported(kPlatformTypeHWND) != kResultTrue) return;

    Frame frame;
    WNDCLASSEXW type{sizeof type};
    type.lpfnWndProc = Frame::Procedure;
    type.hInstance = GetModuleHandleW(nullptr);
    type.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    type.hIcon = LoadIconW(type.hInstance, MAKEINTRESOURCEW(1));
    type.hbrBackground = (HBRUSH)GetStockObject(BLACK_BRUSH);
    type.lpszClassName = L"wiina.Vst";
    RegisterClassExW(&type);

    // Sur l'écran où se trouve la souris, donc celui des préférences.
    POINT mouse{};
    GetCursorPos(&mouse);
    MONITORINFO screen{sizeof screen};
    GetMonitorInfoW(MonitorFromPoint(mouse, MONITOR_DEFAULTTONEAREST), &screen);

    DWORD style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_CLIPCHILDREN;
    if (view->canResize() == kResultTrue) style |= WS_THICKFRAME;
    frame.window = CreateWindowExW(inFront ? WS_EX_TOPMOST : 0, type.lpszClassName, (Wide(plugin.name) + L" - wiina").c_str(), style,
                                   screen.rcWork.left, screen.rcWork.top, 100, 100, nullptr, nullptr, type.hInstance, nullptr);
    if (!frame.window) Fail("fenetre");
    frame.view = view;
    SetWindowLongPtrW(frame.window, GWLP_USERDATA, (LONG_PTR)&frame);

    view->setFrame(&frame);
    frame.Scale();
    ViewRect size;
    if (view->getSize(&size) == kResultTrue) frame.Resize(size.getWidth(), size.getHeight());
    if (view->attached(frame.window, kPlatformTypeHWND) != kResultTrue) Fail("fenetre");
    frame.Scale();
    if (view->getSize(&size) == kResultTrue) frame.Resize(size.getWidth(), size.getHeight());

    RECT rect;
    GetWindowRect(frame.window, &rect);
    int x = (screen.rcWork.left + screen.rcWork.right - (rect.right - rect.left)) / 2;
    int y = (screen.rcWork.top + screen.rcWork.bottom - (rect.bottom - rect.top)) / 2;
    SetWindowPos(frame.window, nullptr, std::max(x, (int)screen.rcWork.left), std::max(y, (int)screen.rcWork.top), 0, 0, SWP_NOSIZE | SWP_NOZORDER);
    ShowWindow(frame.window, SW_SHOWNORMAL);
    SetForegroundWindow(frame.window);
    Say("fenetre");

    int rate = 0;
    for (int candidate : {48000, 44100, 96000})
        if (plugin.Start(candidate)) { rate = candidate; break; }
    if (!rate) Fail("frequence");

    // Le plugin n'applique ses réglages que pendant qu'il traite du son : on lui donne du silence, au rythme normal.
    // Et on écoute ce qu'il en fait : tous ses réglages ne sont pas annoncés, le choix du casque par exemple.
    std::atomic<bool> closed{false};
    std::thread audio([&] {
        Response sent, last;
        int count = 0;
        double seconds = 1;
        while (!closed)
        {
            for (int i = 0; i < 25 && !closed; i++) { plugin.Process(nullptr, nullptr, 0); Sleep(10); }
            if (closed) break;
            Response now = RunImpulses(plugin, rate, seconds, .25f);
            if (seconds < ResponseSeconds && HasLongTail(now))   // une longue réverbération : il faut l'écouter en entier
            {
                seconds = ResponseSeconds;
                plugin.Run(Stereo((size_t)(rate * seconds)));
                continue;
            }
            // Deux fois de suite pareil : le bouton ne bouge plus. Chaque envoi coupe le son un très court instant.
            bool settled = Same(now, last);
            last = now;
            if (!settled || Same(now, sent)) continue;
            if (!Trim(now))
            {
                if (!count) continue;   // pas encore prêt
                now.length = 1;         // réglé sur muet : on l'entend aussi
            }
            sent = last;
            std::wstring preview = folder + L"\\apercu-" + std::to_wstring(++count);
            CreateDirectoryW(preview.c_str(), nullptr);
            Save(preview, now, rate, plugin.Latency());
            Say("apercu " + Utf8(preview));
        }
    });
    while (!frame.closed && !finishAsked) Pump(10);
    ShowWindow(frame.window, SW_HIDE);
    frame.view = nullptr;
    view->setFrame(nullptr);
    view->removed();
    DestroyWindow(frame.window);
    closed = true;
    audio.join();
    plugin.Stop();
}

LONG WINAPI OnCrash(EXCEPTION_POINTERS*)
{
    Fail("plantage");
}

}   // namespace

int main()
{
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    OleInitialize(nullptr);

    int count = 0;
    wchar_t** arguments = CommandLineToArgvW(GetCommandLineW(), &count);
    std::vector<std::wstring> paths;
    bool window = true, inFront = false;
    for (int i = 1; i < count; i++)
    {
        if (std::wstring(arguments[i]) == L"--sans-fenetre") window = false;
        else if (std::wstring(arguments[i]) == L"--devant") inFront = true;
        else paths.push_back(arguments[i]);
    }
    if (paths.size() < 2) Fail("arguments");

    // Un programme lancé par le plugin garderait sinon ces deux-là ouverts, et wiina attendrait sa fin.
    SetHandleInformation(GetStdHandle(STD_INPUT_HANDLE), HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(GetStdHandle(STD_OUTPUT_HANDLE), HANDLE_FLAG_INHERIT, 0);
    std::thread([] {
        char byte;
        DWORD read;
        while (ReadFile(GetStdHandle(STD_INPUT_HANDLE), &byte, 1, &read, nullptr) && read > 0)
            if (byte == 'f') finishAsked = true;
        Quit(2);
    }).detach();

    Plugin plugin;
    plugin.Load(Utf8(paths[0]));
    SetUnhandledExceptionFilter(OnCrash);   // après le chargement : un plugin pose parfois le sien
    plugin.Restore(paths.size() > 2 ? ReadAll(paths[2]) : std::vector<char>());
    Pump(200);

    CreateDirectoryW(paths[1].c_str(), nullptr);
    if (window) ShowEditor(plugin, inFront, paths[1]);

    Say("mesure");
    int measured = 0;
    for (int rate : Rates)
        if (Measure(plugin, rate, paths[1])) measured++;
    if (measured == 0) Fail("frequence");
    WriteAll(paths[1] + L"\\etat.bin", plugin.Save());   // à la fin : le plugin a reçu tous ses réglages

    Say("ok " + plugin.name);
    Quit(0);
}

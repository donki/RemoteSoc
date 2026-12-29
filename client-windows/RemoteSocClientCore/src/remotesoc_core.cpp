// RemoteSocClientCore — implementación del núcleo nativo del cliente Windows.
//   · Captura de pantalla con DXGI Desktop Duplication (Direct3D 11).
//   · Inyección de teclado/ratón con SendInput.
// Ver include/remotesoc_core.h para el contrato C.

#define WIN32_LEAN_AND_MEAN
#include "remotesoc_core.h" // REMOTESOC_CORE_EXPORTS lo define la línea de comandos (/DREMOTESOC_CORE_EXPORTS)

#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <new>

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "user32.lib")

namespace {

template <typename T>
void SafeRelease(T*& p) { if (p) { p->Release(); p = nullptr; } }

// Rectángulo (coordenadas de escritorio) del monitor que se está capturando ahora mismo.
// Lo fija remotesoc_capture_create y lo usa remotesoc_input_inject para mapear el ratón al monitor
// correcto sobre el escritorio virtual. Ancho 0 = no fijado todavía (se usa el primario).
RECT g_activeMonitor = {0, 0, 0, 0};

volatile LONG g_followDesktop = 0;

// Pone este hilo en el escritorio que recibe ahora el teclado. Windows tiene uno para el inicio de sesión y
// los avisos de permisos, y otro para el usuario: ni la captura ni SendInput cruzan de uno a otro.
void AttachToInputDesktop() {
    if (!g_followDesktop) return;
    HDESK input = OpenInputDesktop(0, FALSE, GENERIC_ALL);
    if (!input) return;
    wchar_t wanted[64] = {}, current[64] = {};
    DWORD n = 0;
    GetUserObjectInformationW(input, UOI_NAME, wanted, sizeof(wanted), &n);
    GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), UOI_NAME, current, sizeof(current), &n);
    thread_local HDESK mine = nullptr; // el que abrió este hilo la vez anterior
    if (wcscmp(wanted, current) != 0 && SetThreadDesktop(input)) {
        if (mine) CloseDesktop(mine);
        mine = input;
    } else {
        CloseDesktop(input);
    }
}

struct CaptureContext {
    ID3D11Device*             device   = nullptr;
    ID3D11DeviceContext*      context  = nullptr;
    IDXGIOutputDuplication*   dupl     = nullptr;
    ID3D11Texture2D*          staging  = nullptr; // textura de lectura por CPU
    int                       width    = 0;
    int                       height   = 0;
    bool                      mapped   = false;
};

// (Re)crea la textura de staging (USAGE_STAGING, lectura por CPU) si cambia el tamaño.
bool EnsureStaging(CaptureContext* c, const D3D11_TEXTURE2D_DESC& src) {
    if (c->staging && c->width == (int)src.Width && c->height == (int)src.Height)
        return true;

    SafeRelease(c->staging);
    D3D11_TEXTURE2D_DESC d = {};
    d.Width = src.Width;
    d.Height = src.Height;
    d.MipLevels = 1;
    d.ArraySize = 1;
    d.Format = src.Format;
    d.SampleDesc.Count = 1;
    d.Usage = D3D11_USAGE_STAGING;
    d.BindFlags = 0;
    d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    d.MiscFlags = 0;

    if (FAILED(c->device->CreateTexture2D(&d, nullptr, &c->staging)))
        return false;
    c->width = (int)src.Width;
    c->height = (int)src.Height;
    return true;
}

// Salida número `index` contando las de TODOS los adaptadores (portátiles con dos gráficas, sesiones de
// Escritorio remoto, pantallas virtuales). La primera es la primaria, la que tiene el origen (0,0).
// Con index < 0 solo cuenta. Devuelve el total.
int FindOutput(int index, IDXGIAdapter1** out_adapter, IDXGIOutput** out_output) {
    IDXGIFactory1* factory = nullptr;
    if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory))) return 0;
    int total = 0, position = 1; // la 0 se reserva para la primaria
    for (int pass = 0; pass < 2; ++pass) {
        IDXGIAdapter1* adapter = nullptr;
        for (UINT a = 0; factory->EnumAdapters1(a, &adapter) != DXGI_ERROR_NOT_FOUND; ++a) {
            IDXGIOutput* output = nullptr;
            for (UINT o = 0; adapter->EnumOutputs(o, &output) != DXGI_ERROR_NOT_FOUND; ++o) {
                DXGI_OUTPUT_DESC desc = {};
                if (SUCCEEDED(output->GetDesc(&desc)) && desc.AttachedToDesktop) {
                    bool primary = desc.DesktopCoordinates.left == 0 && desc.DesktopCoordinates.top == 0;
                    if ((pass == 0) == primary) {
                        int mine = primary ? 0 : position++;
                        ++total;
                        if (mine == index && out_output && !*out_output) {
                            *out_output = output; output->AddRef();
                            *out_adapter = adapter; adapter->AddRef();
                        }
                    }
                }
                SafeRelease(output);
            }
            SafeRelease(adapter);
        }
    }
    SafeRelease(factory);
    return total;
}

} // namespace

extern "C" REMOTESOC_API void remotesoc_follow_input_desktop(int32_t enabled) {
    InterlockedExchange(&g_followDesktop, enabled ? 1 : 0);
}

extern "C" REMOTESOC_API void remotesoc_keep_display_on(int32_t wake) {
    SetThreadExecutionState(ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
    if (!wake) return;
    AttachToInputDesktop();
    INPUT in[2] = {}; // un píxel de ida y vuelta: solo el movimiento enciende una pantalla ya apagada
    in[0].type = in[1].type = INPUT_MOUSE;
    in[0].mi.dwFlags = in[1].mi.dwFlags = MOUSEEVENTF_MOVE;
    in[0].mi.dx = 1; in[1].mi.dx = -1;
    SendInput(2, in, sizeof(INPUT));
}

// --- Captura ---

extern "C" REMOTESOC_API int32_t remotesoc_capture_monitor_count(void) {
    AttachToInputDesktop();
    return FindOutput(-1, nullptr, nullptr);
}

extern "C" REMOTESOC_API void* remotesoc_capture_create(int32_t monitor_index) {
    AttachToInputDesktop();
    IDXGIAdapter1* adapter = nullptr;
    IDXGIOutput* output = nullptr;
    FindOutput(monitor_index < 0 ? 0 : monitor_index, &adapter, &output);
    if (!output) return nullptr;

    auto* c = new (std::nothrow) CaptureContext();
    IDXGIOutput1* output1 = nullptr;
    D3D_FEATURE_LEVEL fl;
    // El dispositivo tiene que ser del adaptador que lleva la pantalla (con adaptador, tipo UNKNOWN).
    bool ok = c &&
        SUCCEEDED(D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, nullptr, 0,
                                    D3D11_SDK_VERSION, &c->device, &fl, &c->context)) &&
        SUCCEEDED(output->QueryInterface(__uuidof(IDXGIOutput1), (void**)&output1)) &&
        SUCCEEDED(output1->DuplicateOutput(c->device, &c->dupl));
    if (ok) {
        // Guarda el rectángulo del monitor (coords de escritorio) para el mapeo del ratón.
        DXGI_OUTPUT_DESC od = {};
        if (SUCCEEDED(output->GetDesc(&od))) g_activeMonitor = od.DesktopCoordinates;
    }
    SafeRelease(output1);
    SafeRelease(output);
    SafeRelease(adapter);
    if (!ok && c) {
        SafeRelease(c->dupl);
        SafeRelease(c->context);
        SafeRelease(c->device);
        delete c;
        c = nullptr;
    }
    return c;
}

extern "C" REMOTESOC_API int32_t remotesoc_capture_grab(void* handle, RemoteSocFrame* out_frame, int32_t timeout_ms) {
    auto* c = static_cast<CaptureContext*>(handle);
    if (!c || !c->dupl || !out_frame) return -1;
    if (c->mapped) { c->context->Unmap(c->staging, 0); c->mapped = false; }

    DXGI_OUTDUPL_FRAME_INFO info = {};
    IDXGIResource* res = nullptr;
    HRESULT hr = c->dupl->AcquireNextFrame((UINT)timeout_ms, &info, &res);
    if (hr == DXGI_ERROR_WAIT_TIMEOUT) return 0;
    if (FAILED(hr)) { SafeRelease(res); return -1; }
    // Solo se ha movido el puntero (que no va en la imagen): no hay nada que copiar.
    if (info.LastPresentTime.QuadPart == 0 && c->staging) {
        SafeRelease(res);
        c->dupl->ReleaseFrame();
        return 0;
    }

    ID3D11Texture2D* tex = nullptr;
    if (FAILED(res->QueryInterface(__uuidof(ID3D11Texture2D), (void**)&tex))) {
        SafeRelease(res);
        c->dupl->ReleaseFrame();
        return -1;
    }

    D3D11_TEXTURE2D_DESC desc = {};
    tex->GetDesc(&desc);

    int rc = -1;
    if (EnsureStaging(c, desc)) {
        c->context->CopyResource(c->staging, tex);
        SafeRelease(tex);
        c->dupl->ReleaseFrame(); // ya tenemos copia en staging

        D3D11_MAPPED_SUBRESOURCE map = {};
        if (SUCCEEDED(c->context->Map(c->staging, 0, D3D11_MAP_READ, 0, &map))) {
            c->mapped = true;
            LARGE_INTEGER qpc; QueryPerformanceCounter(&qpc);
            out_frame->data = static_cast<const uint8_t*>(map.pData);
            out_frame->width = c->width;
            out_frame->height = c->height;
            out_frame->stride = (int32_t)map.RowPitch;
            out_frame->timestamp_qpc = (uint64_t)qpc.QuadPart;
            rc = 1;
        }
    } else {
        SafeRelease(tex);
        c->dupl->ReleaseFrame();
    }
    SafeRelease(res);
    return rc;
}

extern "C" REMOTESOC_API void remotesoc_capture_release_frame(void* handle) {
    auto* c = static_cast<CaptureContext*>(handle);
    if (c && c->mapped) { c->context->Unmap(c->staging, 0); c->mapped = false; }
}

extern "C" REMOTESOC_API void remotesoc_capture_destroy(void* handle) {
    auto* c = static_cast<CaptureContext*>(handle);
    if (!c) return;
    if (c->mapped && c->staging) c->context->Unmap(c->staging, 0);
    SafeRelease(c->staging);
    SafeRelease(c->dupl);
    SafeRelease(c->context);
    SafeRelease(c->device);
    delete c;
}

// --- Inyección de entrada ---

extern "C" REMOTESOC_API void remotesoc_input_inject(const RemoteSocInputEvent* ev) {
    if (!ev) return;
    AttachToInputDesktop();
    INPUT in = {};

    switch (ev->kind) {
    case REMOTESOC_INPUT_MOUSE_MOVE: {
        // ev->x,y vienen normalizados 0..65535 RELATIVOS al monitor que se está capturando.
        // Se traducen a píxel dentro de ese monitor y de ahí a coordenadas normalizadas del
        // ESCRITORIO VIRTUAL (MOUSEEVENTF_VIRTUALDESK), para que el cursor caiga en el monitor
        // correcto aunque no sea el primario. Si aún no hay monitor fijado, cae al primario.
        in.type = INPUT_MOUSE;
        const RECT& m = g_activeMonitor;
        if (m.right > m.left && m.bottom > m.top) {
            int px = m.left + (int)((int64_t)ev->x * (m.right - m.left) / 65535);
            int py = m.top  + (int)((int64_t)ev->y * (m.bottom - m.top) / 65535);
            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            in.mi.dx = (LONG)((int64_t)(px - vx) * 65535 / (vw > 1 ? vw - 1 : 1));
            in.mi.dy = (LONG)((int64_t)(py - vy) * 65535 / (vh > 1 ? vh - 1 : 1));
            in.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
        } else {
            in.mi.dx = ev->x;
            in.mi.dy = ev->y;
            in.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE;
        }
        break;
    }

    case REMOTESOC_INPUT_MOUSE_BUTTON: {
        in.type = INPUT_MOUSE;
        DWORD down = 0, up = 0;
        switch (ev->code) {
        case 0: down = MOUSEEVENTF_LEFTDOWN;   up = MOUSEEVENTF_LEFTUP;   break;
        case 1: down = MOUSEEVENTF_RIGHTDOWN;  up = MOUSEEVENTF_RIGHTUP;  break;
        case 2: down = MOUSEEVENTF_MIDDLEDOWN; up = MOUSEEVENTF_MIDDLEUP; break;
        default: return;
        }
        in.mi.dwFlags = ev->down ? down : up;
        break;
    }

    case REMOTESOC_INPUT_WHEEL:
        in.type = INPUT_MOUSE;
        in.mi.dwFlags = MOUSEEVENTF_WHEEL;
        in.mi.mouseData = (DWORD)ev->wheel;
        break;

    case REMOTESOC_INPUT_KEY:
        in.type = INPUT_KEYBOARD;
        in.ki.wVk = (WORD)ev->code;
        in.ki.dwFlags = ev->down ? 0 : KEYEVENTF_KEYUP;
        in.ki.wScan = (WORD)MapVirtualKeyW((UINT)ev->code, MAPVK_VK_TO_VSC);
        switch (ev->code) { // teclas «extendidas»: sin la marca, Mayús+flecha escribe números del teclado numérico
        case VK_LEFT: case VK_RIGHT: case VK_UP: case VK_DOWN: case VK_HOME: case VK_END: case VK_PRIOR:
        case VK_NEXT: case VK_INSERT: case VK_DELETE: case VK_LWIN: case VK_RWIN: case VK_APPS:
        case VK_RCONTROL: case VK_RMENU: case VK_DIVIDE: case VK_SNAPSHOT:
            in.ki.dwFlags |= KEYEVENTF_EXTENDEDKEY;
        }
        break;

    case REMOTESOC_INPUT_TEXT: { // un carácter tal cual, sea cual sea la distribución del teclado
        INPUT pair[2] = {};
        for (INPUT& i : pair) {
            i.type = INPUT_KEYBOARD;
            i.ki.wScan = (WORD)ev->code;
            i.ki.dwFlags = KEYEVENTF_UNICODE;
        }
        pair[1].ki.dwFlags |= KEYEVENTF_KEYUP;
        SendInput(2, pair, sizeof(INPUT));
        return;
    }

    default:
        return;
    }

    SendInput(1, &in, sizeof(INPUT));
}

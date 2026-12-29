// RemoteSocClientCore — ¿se puede escribir en lo que tiene ahora el foco?
// Lo pregunta el agente tras un clic, para que el visor del móvil saque el teclado. Usa UI Automation
// (vale para Win32, WPF, navegadores…) y, si no aclara nada, mira si hay un cursor de texto parpadeando.

#include "remotesoc_core.h"

#include <windows.h>
#include <uiautomation.h>
#include <wrl/client.h>

#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "oleaut32.lib")
#pragma comment(lib, "user32.lib")

using Microsoft::WRL::ComPtr;

namespace {

// 1 = se puede escribir, 0 = no, -1 = no se sabe.
int AskAutomation() {
    ComPtr<IUIAutomation> automation;
    if (FAILED(CoCreateInstance(__uuidof(CUIAutomation8), nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&automation)))) return -1;
    ComPtr<IUIAutomation2> limits;
    if (SUCCEEDED(automation.As(&limits))) { // un programa colgado no puede retener la consulta
        limits->put_ConnectionTimeout(1000);
        limits->put_TransactionTimeout(1000);
    }

    ComPtr<IUIAutomationElement> focused;
    if (FAILED(automation->GetFocusedElement(&focused)) || !focused) return -1;
    BOOL enabled = TRUE;
    if (SUCCEEDED(focused->get_CurrentIsEnabled(&enabled)) && !enabled) return 0;
    CONTROLTYPEID type = 0;
    focused->get_CurrentControlType(&type);

    ComPtr<IUIAutomationValuePattern> value;
    BOOL readOnly = FALSE;
    bool hasValue = SUCCEEDED(focused->GetCurrentPatternAs(UIA_ValuePatternId, IID_PPV_ARGS(&value))) && value &&
                    SUCCEEDED(value->get_CurrentIsReadOnly(&readOnly));

    if (type == UIA_EditControlTypeId) return readOnly ? 0 : 1;
    if (type == UIA_DocumentControlTypeId && hasValue) return readOnly ? 0 : 1; // una página web es de solo lectura
    if (type == UIA_ComboBoxControlTypeId) {                                    // solo los desplegables en los que se escribe
        ComPtr<IUIAutomationTextPattern> text;
        return SUCCEEDED(focused->GetCurrentPatternAs(UIA_TextPatternId, IID_PPV_ARGS(&text))) && text && !readOnly ? 1 : 0;
    }
    return -1;
}

int AskCaret() {
    HWND front = GetForegroundWindow();
    if (!front) return 0;
    wchar_t cls[64] = {};
    GetClassNameW(front, cls, 64);
    if (!wcscmp(cls, L"ConsoleWindowClass") || !wcscmp(cls, L"CASCADIA_HOSTING_WINDOW_CLASS")) return 1; // consolas
    GUITHREADINFO info = {};
    info.cbSize = sizeof(info);
    return GetGUIThreadInfo(GetWindowThreadProcessId(front, nullptr), &info) && info.hwndCaret ? 1 : 0;
}

} // namespace

extern "C" REMOTESOC_API int32_t remotesoc_text_focus(void) {
    HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    int answer = AskAutomation();
    if (SUCCEEDED(com)) CoUninitialize();
    return answer >= 0 ? answer : AskCaret();
}

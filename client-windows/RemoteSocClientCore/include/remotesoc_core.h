// RemoteSocClientCore — ABI C del núcleo nativo del cliente Windows de RemoteSoc.
//
// Expone la captura de pantalla (DXGI Desktop Duplication) y la inyección de entrada
// (SendInput) como una superficie C estable, pensada para invocarse por P/Invoke desde la
// capa .NET (RemoteSoc.Client), que es quien posee el socket de relay y el protocolo de sesión.
//
// Reparto de responsabilidades (stack C++ + C#):
//   · C++ (este módulo): captura de frames y, más adelante, códec por Media Foundation, e
//     inyección de teclado/ratón.
//   · C#  (RemoteSoc.Client): conexión al relay, handshake, cifrado de sesión y orquestación.

#ifndef REMOTESOC_CORE_H
#define REMOTESOC_CORE_H

#include <stdint.h>

#ifdef REMOTESOC_CORE_EXPORTS
#define REMOTESOC_API __declspec(dllexport)
#else
#define REMOTESOC_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

// --- Escritorio que se ve ---

// Con 1, la captura y la entrada siguen al escritorio que recibe el teclado (inicio de sesión, bloqueo,
// avisos de permisos). Solo lo consigue un proceso del sistema; por defecto no se hace.
REMOTESOC_API void remotesoc_follow_input_desktop(int32_t enabled);

// Mantiene encendida la pantalla y, con `wake`, la despierta. Hay que repetirlo de vez en cuando.
REMOTESOC_API void remotesoc_keep_display_on(int32_t wake);

// --- Captura de pantalla ---

// Frame capturado. El puntero `data` apunta a memoria mapeada del backend y solo es válido
// hasta la siguiente llamada a remotesoc_capture_release_frame() sobre el mismo handle.
// Formato: BGRA de 8 bits por canal, de arriba a abajo.
typedef struct RemoteSocFrame {
    const uint8_t* data;
    int32_t        width;
    int32_t        height;
    int32_t        stride;        // bytes por fila (puede ser mayor que width*4)
    uint64_t       timestamp_qpc; // QueryPerformanceCounter en el momento de la captura
} RemoteSocFrame;

// Crea un capturador del monitor indicado (de todos los adaptadores; el primario es el 0).
// Devuelve un handle opaco o NULL si falla. Fija además el monitor activo para el mapeo del
// ratón en remotesoc_input_inject (coordenadas relativas a ese monitor sobre el escritorio virtual).
REMOTESOC_API void* remotesoc_capture_create(int32_t monitor_index);

// Número de monitores capturables (de todos los adaptadores). >=1, o 0 si no se puede consultar.
REMOTESOC_API int32_t remotesoc_capture_monitor_count(void);

// Intenta obtener el siguiente frame. Devuelve:
//   1  = frame disponible (rellena *out_frame),
//   0  = timeout sin cambios,
//  -1  = error (p.ej. pérdida de acceso; conviene recrear el capturador).
REMOTESOC_API int32_t remotesoc_capture_grab(void* handle, RemoteSocFrame* out_frame, int32_t timeout_ms);

// Libera el frame en curso (desmapea el recurso). Debe llamarse tras cada grab que devuelva 1.
REMOTESOC_API void remotesoc_capture_release_frame(void* handle);

// Destruye el capturador y libera todos sus recursos.
REMOTESOC_API void remotesoc_capture_destroy(void* handle);

// --- Diferencias entre fotogramas ---
//
// Guarda una copia del fotograma anterior y dice qué zonas han cambiado, para comprimir y enviar solo
// esas. Con `half` reduce la imagen a la mitad (media de 2x2), para pantallas muy grandes.

typedef struct RemoteSocRect { int32_t x, y, width, height; } RemoteSocRect;

REMOTESOC_API void* remotesoc_differ_create(void);
// Devuelve el número de zonas (0 = igual que antes, -1 = error). La primera vez, o si cambia el tamaño
// o con `full`, es una sola zona con toda la imagen. `out` (BGRA, stride = ancho*4) es del differ y
// vale hasta la siguiente llamada: el fotograma capturado se puede liberar ya.
REMOTESOC_API int32_t remotesoc_differ_process(void* handle,
    const uint8_t* bgra, int32_t width, int32_t height, int32_t stride, int32_t half, int32_t full,
    RemoteSocRect* rects, int32_t max_rects,
    const uint8_t** out, int32_t* out_width, int32_t* out_height);
REMOTESOC_API void remotesoc_differ_destroy(void* handle);

// --- Inyección de entrada ---

typedef enum RemoteSocInputKind {
    REMOTESOC_INPUT_MOUSE_MOVE   = 0, // x,y normalizados a [0,65535] sobre el escritorio virtual
    REMOTESOC_INPUT_MOUSE_BUTTON = 1, // code: 0=izq 1=der 2=medio ; down: 1=pulsar 0=soltar
    REMOTESOC_INPUT_KEY          = 2, // code: virtual-key ; down: 1=pulsar 0=soltar
    REMOTESOC_INPUT_WHEEL        = 3, // wheel: delta (múltiplos de 120)
    REMOTESOC_INPUT_TEXT         = 4, // code: unidad UTF-16 ; se pulsa y se suelta
} RemoteSocInputKind;

typedef struct RemoteSocInputEvent {
    int32_t kind;   // RemoteSocInputKind
    int32_t x;
    int32_t y;
    int32_t code;
    int32_t down;
    int32_t wheel;
} RemoteSocInputEvent;

// Inyecta un evento de entrada en la sesión local (vía SendInput).
REMOTESOC_API void remotesoc_input_inject(const RemoteSocInputEvent* ev);

// 1 = lo que tiene el foco admite texto, 0 = no. Puede tardar: no llamar desde el hilo de la interfaz.
REMOTESOC_API int32_t remotesoc_text_focus(void);

// --- Códec de vídeo ---
//
// Primera implementación real: MJPEG vía WIC (compresión por frame, robusta). La misma ABI
// admite sustituir el backend por H.264/Media Foundation (inter-frame) sin tocar las capas
// superiores. Los punteros de salida son propiedad del códec y válidos hasta la siguiente
// llamada sobre el mismo handle o hasta destruirlo.

// Encoder: BGRA -> bytes comprimidos. `quality` 1..100.
REMOTESOC_API void* remotesoc_encoder_create(int32_t quality);
REMOTESOC_API int32_t remotesoc_encoder_encode(void* handle,
    const uint8_t* bgra, int32_t width, int32_t height, int32_t stride,
    const uint8_t** out_data, int32_t* out_len);
REMOTESOC_API void remotesoc_encoder_destroy(void* handle);

// Ajustes en caliente del encoder (sin recrearlo): calidad 1..100 y blanco y negro (0/1).
REMOTESOC_API void remotesoc_encoder_set_quality(void* handle, int32_t quality);
REMOTESOC_API void remotesoc_encoder_set_grayscale(void* handle, int32_t grayscale);

// Decoder: bytes comprimidos -> BGRA (top-down).
REMOTESOC_API void* remotesoc_decoder_create(void);
REMOTESOC_API int32_t remotesoc_decoder_decode(void* handle,
    const uint8_t* data, int32_t len,
    const uint8_t** out_bgra, int32_t* out_width, int32_t* out_height, int32_t* out_stride);
REMOTESOC_API void remotesoc_decoder_destroy(void* handle);

#ifdef __cplusplus
} // extern "C"
#endif

#endif // REMOTESOC_CORE_H

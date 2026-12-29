using System.Runtime.InteropServices;

namespace RemoteSoc.Client;

/// <summary>
/// Envoltura P/Invoke del núcleo nativo <c>RemoteSocClientCore.dll</c> (captura DXGI + inyección
/// de input). Mantiene el plano de medios en C++ y deja la orquestación/transporte en C#.
/// </summary>
public static class NativeCore
{
    private const string Dll = "RemoteSocClientCore";

    [StructLayout(LayoutKind.Sequential)]
    public struct Frame
    {
        public IntPtr Data;          // BGRA top-down; válido hasta ReleaseFrame
        public int Width;
        public int Height;
        public int Stride;           // bytes por fila
        public ulong TimestampQpc;
    }

    public enum InputKind
    {
        MouseMove = 0,
        MouseButton = 1,
        Key = 2,
        Wheel = 3,
        Text = 4,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvent
    {
        public int Kind;
        public int X;
        public int Y;
        public int Code;
        public int Down;
        public int Wheel;
    }

    /// <summary>Captura y entrada siguen al escritorio visible (inicio de sesión, bloqueo…). Solo como sistema.</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_follow_input_desktop", CallingConvention = CallingConvention.Cdecl)]
    public static extern void FollowInputDesktop(int enabled);

    /// <summary>Mantiene encendida la pantalla y, con <paramref name="wake"/>, la despierta. Hay que repetirlo.</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_keep_display_on", CallingConvention = CallingConvention.Cdecl)]
    public static extern void KeepDisplayOn(int wake);

    [DllImport(Dll, EntryPoint = "remotesoc_capture_create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr CaptureCreate(int monitorIndex);

    /// <summary>Número de monitores capturables (>=1, o 0 si no se puede consultar).</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_capture_monitor_count", CallingConvention = CallingConvention.Cdecl)]
    public static extern int CaptureMonitorCount();

    /// <summary>1 = frame disponible, 0 = timeout, -1 = error (recrear el capturador).</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_capture_grab", CallingConvention = CallingConvention.Cdecl)]
    public static extern int CaptureGrab(IntPtr handle, ref Frame frame, int timeoutMs);

    [DllImport(Dll, EntryPoint = "remotesoc_capture_release_frame", CallingConvention = CallingConvention.Cdecl)]
    public static extern void CaptureReleaseFrame(IntPtr handle);

    [DllImport(Dll, EntryPoint = "remotesoc_capture_destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern void CaptureDestroy(IntPtr handle);

    [DllImport(Dll, EntryPoint = "remotesoc_input_inject", CallingConvention = CallingConvention.Cdecl)]
    public static extern void InputInject(ref InputEvent ev);

    /// <summary>1 = lo que tiene el foco admite texto. Puede tardar: nunca desde el hilo de la interfaz.</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_text_focus", CallingConvention = CallingConvention.Cdecl)]
    public static extern int TextFocus();

    // Con el reloj normal de Windows (15,6 ms) una espera de 20 ms dura 31 y la imagen se queda en 21 fps.
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] public static extern uint BeginPreciseTimer(uint ms);
    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")] public static extern uint EndPreciseTimer(uint ms);

    // --- Zonas que cambian ---

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int X, Y, Width, Height; }

    [DllImport(Dll, EntryPoint = "remotesoc_differ_create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr DifferCreate();

    /// <summary>Número de zonas cambiadas (0 = ninguna, -1 = error); la imagen de <paramref name="output"/>
    /// (BGRA, stride = ancho*4) vale hasta la siguiente llamada.</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_differ_process", CallingConvention = CallingConvention.Cdecl)]
    public static extern int DifferProcess(IntPtr handle, IntPtr bgra, int width, int height, int stride,
        int half, int full, [Out] Rect[] rects, int maxRects, out IntPtr output, out int outWidth, out int outHeight);

    [DllImport(Dll, EntryPoint = "remotesoc_differ_destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern void DifferDestroy(IntPtr handle);

    // --- Códec ---

    [DllImport(Dll, EntryPoint = "remotesoc_encoder_create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr EncoderCreate(int quality);

    /// <summary>1 = ok (out_data/out_len válidos hasta la próxima llamada), 0 = error.</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_encoder_encode", CallingConvention = CallingConvention.Cdecl)]
    public static extern int EncoderEncode(IntPtr handle, IntPtr bgra, int width, int height, int stride,
        out IntPtr outData, out int outLen);

    [DllImport(Dll, EntryPoint = "remotesoc_encoder_destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern void EncoderDestroy(IntPtr handle);

    [DllImport(Dll, EntryPoint = "remotesoc_encoder_set_quality", CallingConvention = CallingConvention.Cdecl)]
    public static extern void EncoderSetQuality(IntPtr handle, int quality);

    [DllImport(Dll, EntryPoint = "remotesoc_encoder_set_grayscale", CallingConvention = CallingConvention.Cdecl)]
    public static extern void EncoderSetGrayscale(IntPtr handle, int grayscale);

    [DllImport(Dll, EntryPoint = "remotesoc_decoder_create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr DecoderCreate();

    /// <summary>1 = ok (out_bgra válido hasta la próxima llamada), 0 = error.</summary>
    [DllImport(Dll, EntryPoint = "remotesoc_decoder_decode", CallingConvention = CallingConvention.Cdecl)]
    public static extern int DecoderDecode(IntPtr handle, byte[] data, int len,
        out IntPtr outBgra, out int outWidth, out int outHeight, out int outStride);

    [DllImport(Dll, EntryPoint = "remotesoc_decoder_destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern void DecoderDestroy(IntPtr handle);
}

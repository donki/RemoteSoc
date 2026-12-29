using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Views.InputMethods;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.Android;

/// <summary>
/// Vista de control remoto por gestos, pensada para móvil:
///   · 1 dedo arrastra → mueve el cursor (auto-paneo al ampliar para mantenerlo visible).
///   · Tocar → clic izquierdo donde se toca. Doble toque → doble clic.
///   · Mantener pulsado → clic donde está el cursor; sin levantar el dedo, arrastra.
///   · 2 dedos toque → clic derecho. 2 dedos arrastrar → rueda/scroll.
///   · Pellizco → zoom.
/// Recibe además el teclado del móvil. Expone eventos de input que la actividad reenvía a la sesión.
/// </summary>
public sealed class RemoteView : View
{
    private Bitmap? _frame;
    private int _rw, _rh;
    private float _zoom = 1f, _panX, _panY;
    private PointF _cursor = new(0, 0);
    private bool _cursorInit;
    private readonly Paint _smooth = new(PaintFlags.FilterBitmap);   // al reducir, sin dientes de sierra

    private readonly ScaleGestureDetector _scaleDet;
    private readonly GestureDetector _gestureDet;
    private readonly int _slop;

    // estado de gestos
    private bool _dragging;        // botón izq mantenido (long-press + arrastre)
    private bool _moved;
    private int _maxPointers;
    private long _downTime;
    private float _startX, _startY;
    private float _scrollAccum;

    public event Action<int, int>? Move;       // cursor normalizado 0..65535
    public event Action<int, bool>? ButtonEvent; // code (0=izq,1=der,2=medio), down
    public event Action<int>? Wheel;            // delta (±120)
    public event Action<InputMessage>? Typed;   // teclas y texto del teclado del móvil

    private readonly RemoteKeyboard _keyboard;

    public RemoteView(Context c) : base(c)
    {
        _scaleDet = new ScaleGestureDetector(c, new ScaleListener(this));
        _gestureDet = new GestureDetector(c, new GestureListener(this));
        _slop = ViewConfiguration.Get(c)!.ScaledTouchSlop;
        SetBackgroundColor(AndroidTheme.Canvas);
        _keyboard = new RemoteKeyboard(m => Typed?.Invoke(m));
        Focusable = FocusableInTouchMode = true;
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) DefaultFocusHighlightEnabled = false;
    }

    // La imagen la cambia el hilo de la sesión y la dibuja el de la interfaz.
    private readonly Lock _frameLock = new();
    private Canvas? _frameCanvas;

    /// <summary>Imagen entera nueva (desde el hilo de la sesión).</summary>
    public void SetFrame(Bitmap bmp)
    {
        lock (_frameLock)
        {
            var old = _frame;
            _frame = bmp;
            _frameCanvas = new Canvas(bmp);
            // Al cambiar de tamaño (otra pantalla, otra calidad) el puntero sigue en el mismo sitio.
            _cursor = _cursorInit && _rw > 0 ? new PointF(_cursor.X * bmp.Width / _rw, _cursor.Y * bmp.Height / _rh) : new PointF(bmp.Width / 2f, bmp.Height / 2f);
            _cursorInit = true;
            (_rw, _rh) = (bmp.Width, bmp.Height);
            old?.Recycle();
        }
    }

    /// <summary>Una zona que ha cambiado, encima de la imagen que hay.</summary>
    public void SetPatch(Bitmap zone, int x, int y)
    {
        lock (_frameLock) _frameCanvas?.DrawBitmap(zone, x, y, null);
    }

    private float Density => Resources!.DisplayMetrics!.Density;
    private float BaseScale => (_rw <= 0 || _rh <= 0) ? 1f : Math.Min((float)Width / _rw, (float)Height / _rh);
    private float ContentScale => BaseScale * _zoom;
    private float OriginX => (Width - _rw * ContentScale) / 2f + _panX;
    private float OriginY => (Height - _rh * ContentScale) / 2f + _panY;

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (_frame is null) return;
        float cs = ContentScale;
        var dst = new RectF(OriginX, OriginY, OriginX + _rw * cs, OriginY + _rh * cs);
        lock (_frameLock) canvas.DrawBitmap(_frame, null, dst, _smooth);
        DrawCursor(canvas, OriginX + _cursor.X * cs, OriginY + _cursor.Y * cs);
    }

    private void DrawCursor(Canvas canvas, float x, float y)
    {
        float s = 22 * Density;
        float[] pts = { 0f, 0f, 0f, 0.85f, 0.22f, 0.62f, 0.38f, 1.0f, 0.52f, 0.93f, 0.36f, 0.56f, 0.62f, 0.56f };
        var path = new global::Android.Graphics.Path();
        path.MoveTo(x + pts[0] * s, y + pts[1] * s);
        for (int i = 2; i < pts.Length; i += 2) path.LineTo(x + pts[i] * s, y + pts[i + 1] * s);
        path.Close();
        using var outline = new Paint { AntiAlias = true, Color = Color.Black };
        outline.SetStyle(Paint.Style.Stroke);
        outline.StrokeWidth = 3 * Density;
        using var fill = new Paint { AntiAlias = true, Color = _dragging ? Color.Rgb(0x63, 0x5B, 0xF2) : Color.White };
        fill.SetStyle(Paint.Style.Fill);
        canvas.DrawPath(path, outline);
        canvas.DrawPath(path, fill);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        _scaleDet.OnTouchEvent(e);
        _gestureDet.OnTouchEvent(e);

        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _downTime = e.EventTime; _maxPointers = 1; _moved = false;
                _startX = e.GetX(); _startY = e.GetY(); _scrollAccum = 0;
                break;
            case MotionEventActions.PointerDown:
                _maxPointers = Math.Max(_maxPointers, e.PointerCount);
                break;
            case MotionEventActions.Move:
                if (!_moved)
                {
                    float dx = e.GetX() - _startX, dy = e.GetY() - _startY;
                    if (dx * dx + dy * dy > _slop * _slop) _moved = true;
                }
                break;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                if (_dragging) { ButtonEvent?.Invoke(0, false); _dragging = false; Invalidate(); }
                else if (_maxPointers >= 2 && !_moved && !_scaleDet.IsInProgress && (e.EventTime - _downTime) < 300)
                {
                    ButtonEvent?.Invoke(1, true); ButtonEvent?.Invoke(1, false); // clic derecho
                }
                break;
        }
        return true;
    }

    // --- Teclado ---

    private InputMethodManager Ime => (InputMethodManager)Context!.GetSystemService(Context.InputMethodService)!;

    public void ShowKeyboard()
    {
        RequestFocus();
        Ime.ShowSoftInput(this, ShowFlags.Implicit);
    }

    public void HideKeyboard() => Ime.HideSoftInputFromWindow(WindowToken, HideSoftInputFlags.None);

    public override bool OnCheckIsTextEditor() => true;

    public override IInputConnection? OnCreateInputConnection(EditorInfo? info)
    {
        // Sin sugerencias ni aprendizaje: lo que se escribe en el otro equipo no es cosa del teclado. No se pide el
        // tipo «contraseña»: algunos móviles sacan entonces un teclado aparte, sin tildes ni eñe.
        info!.InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextFlagNoSuggestions;
        info.ImeOptions = (ImeFlags)ImeAction.None | ImeFlags.NoExtractUi | ImeFlags.NoFullscreen | ImeFlags.NoEnterAction
                          | (ImeFlags)0x1000000 /* NO_PERSONALIZED_LEARNING, desde Android 8 */;
        _keyboard.FinishComposing();
        return new Connection(this);
    }

    // Teclas sueltas: las del teclado en pantalla y las de un teclado físico.
    private bool HandleKey(KeyEvent e)
    {
        int vk = e.KeyCode switch
        {
            Keycode.Enter or Keycode.NumpadEnter => RemoteKeyboard.Enter,
            Keycode.Del => RemoteKeyboard.Backspace,
            Keycode.ForwardDel => RemoteKeyboard.Delete,
            Keycode.Tab => RemoteKeyboard.Tab,
            Keycode.Escape => 0x1B,
            Keycode.PageUp => 0x21,
            Keycode.PageDown => 0x22,
            Keycode.MoveEnd => 0x23,
            Keycode.MoveHome => 0x24,
            Keycode.DpadLeft => 0x25,
            Keycode.DpadUp => 0x26,
            Keycode.DpadRight => 0x27,
            Keycode.DpadDown => 0x28,
            >= Keycode.A and <= Keycode.Z when e.IsCtrlPressed => 'A' + (e.KeyCode - Keycode.A),
            _ => 0,
        };
        int unicode = vk == 0 && !e.IsCtrlPressed ? e.UnicodeChar : 0;
        if (vk == 0 && unicode <= 0) return false;    // Atrás, volumen…: para Android
        if (e.Action != KeyEventActions.Down) return true;
        if (vk != 0) _keyboard.PressKey(vk, e.IsCtrlPressed);
        else { _keyboard.FinishComposing(); _keyboard.Commit(char.ConvertFromUtf32(unicode)); }
        return true;
    }

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e) => (e is not null && HandleKey(e)) || base.OnKeyDown(keyCode, e);
    public override bool OnKeyUp(Keycode keyCode, KeyEvent? e) => (e is not null && HandleKey(e)) || base.OnKeyUp(keyCode, e);

    private sealed class Connection(RemoteView v) : BaseInputConnection(v, false)
    {
        public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition) { v._keyboard.Commit(text?.ToString() ?? ""); return true; }
        public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition) { v._keyboard.Compose(text?.ToString() ?? ""); return true; }
        public override bool FinishComposingText() { v._keyboard.FinishComposing(); return true; }
        public override bool SetComposingRegion(int start, int end) => true;
        public override bool DeleteSurroundingText(int beforeLength, int afterLength) { v._keyboard.DeleteAround(beforeLength, afterLength); return true; }
        public override bool PerformEditorAction(ImeAction actionCode) { v._keyboard.PressKey(RemoteKeyboard.Enter); return true; }
        public override bool SendKeyEvent(KeyEvent? e) => e is not null && (v.HandleKey(e) || base.SendKeyEvent(e));
    }

    // Al salir el teclado queda menos alto: la imagen conserva su tamaño y se desplaza hasta el cursor.
    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        if (w != oldw || oldh <= 0 || h <= 0 || _rw <= 0) return;
        float before = Math.Min((float)oldw / _rw, (float)oldh / _rh) * _zoom;
        _zoom = Math.Clamp(before / BaseScale, 1f, 6f);
        if (_zoom <= 1.001f) (_zoom, _panX, _panY) = (1f, 0, 0);
        EnsureCursorVisible();
    }

    private void SendCursor()
    {
        if (_rw > 0 && _rh > 0)
            Move?.Invoke(
                Math.Clamp((int)(_cursor.X / _rw * 65535), 0, 65535),
                Math.Clamp((int)(_cursor.Y / _rh * 65535), 0, 65535));
        Invalidate();
    }

    // Lleva el cursor a donde se ha tocado. En los márgenes, fuera de la imagen, se queda donde estaba.
    private void PointAt(float x, float y)
    {
        float cs = ContentScale, ix = (x - OriginX) / cs, iy = (y - OriginY) / cs;
        if (ix < 0 || iy < 0 || ix >= _rw || iy >= _rh) return;
        (_cursor.X, _cursor.Y) = (ix, iy);
        SendCursor();
    }

    private void MoveCursorBy(float dxView, float dyView)
    {
        float cs = ContentScale;
        _cursor.X = Math.Clamp(_cursor.X + dxView / cs, 0, _rw);
        _cursor.Y = Math.Clamp(_cursor.Y + dyView / cs, 0, _rh);
        EnsureCursorVisible();
        SendCursor();
    }

    private void EnsureCursorVisible()
    {
        if (_zoom <= 1.001f) return;
        float cs = ContentScale;
        float sx = OriginX + _cursor.X * cs, sy = OriginY + _cursor.Y * cs;
        float mx = Width * 0.15f, my = Height * 0.15f;
        if (sx < mx) _panX += mx - sx; else if (sx > Width - mx) _panX -= sx - (Width - mx);
        if (sy < my) _panY += my - sy; else if (sy > Height - my) _panY -= sy - (Height - my);
    }

    private void Scroll(float dy)
    {
        _scrollAccum += dy;
        float step = 14 * Density;
        while (Math.Abs(_scrollAccum) >= step)
        {
            int sign = _scrollAccum > 0 ? 1 : -1;
            Wheel?.Invoke(sign * 120);
            _scrollAccum -= sign * step;
        }
    }

    private void ZoomAround(float factor, float focusX, float focusY)
    {
        float oldCs = ContentScale;
        float imgX = (focusX - OriginX) / oldCs;
        float imgY = (focusY - OriginY) / oldCs;
        _zoom = Math.Clamp(_zoom * factor, 1f, 6f);
        float newCs = ContentScale;
        _panX = focusX - imgX * newCs - (Width - _rw * newCs) / 2f;
        _panY = focusY - imgY * newCs - (Height - _rh * newCs) / 2f;
        Invalidate();
    }

    private sealed class ScaleListener(RemoteView v) : ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        public override bool OnScale(ScaleGestureDetector d) { v.ZoomAround(d.ScaleFactor, d.FocusX, d.FocusY); return true; }
    }

    private sealed class GestureListener(RemoteView v) : GestureDetector.SimpleOnGestureListener
    {
        public override bool OnDown(MotionEvent e) => true;

        public override bool OnScroll(MotionEvent? e1, MotionEvent e2, float distanceX, float distanceY)
        {
            if (e2.PointerCount >= 2)
            {
                if (!v._scaleDet.IsInProgress) v.Scroll(distanceY);
            }
            else
            {
                v.MoveCursorBy(-distanceX, -distanceY);
            }
            return true;
        }

        public override bool OnSingleTapUp(MotionEvent e)
        {
            if (!v._dragging) { v.PointAt(e.GetX(), e.GetY()); v.ButtonEvent?.Invoke(0, true); v.ButtonEvent?.Invoke(0, false); }
            return true;
        }

        public override bool OnDoubleTap(MotionEvent e)
        {
            // El primer clic ya salió con el primer toque; aquí va solo el segundo, en el mismo sitio.
            v.ButtonEvent?.Invoke(0, true); v.ButtonEvent?.Invoke(0, false);
            return true;
        }

        public override void OnLongPress(MotionEvent e)
        {
            v._dragging = true;
            v.ButtonEvent?.Invoke(0, true); // mantener botón izq para arrastrar
            v.Invalidate();
        }
    }
}

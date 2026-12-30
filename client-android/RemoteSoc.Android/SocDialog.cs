using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Orientation = Android.Widget.Orientation;

namespace RemoteSoc.Android;

/// <summary>
/// Cuadro de diálogo propio, claro u oscuro como el resto de la aplicación. El contenido se desplaza y los
/// botones, con icono, quedan siempre a la vista abajo: con la letra grande los del sistema se cortaban.
/// </summary>
internal sealed class SocDialog
{
    private readonly Context _context;
    private readonly Dialog _dialog;
    private readonly LinearLayout _buttons;

    /// <summary>Donde se pone el contenido.</summary>
    public LinearLayout Body { get; }

    public SocDialog(Context c, string title)
    {
        _context = c;
        _dialog = new Dialog(c);
        _dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);

        var root = new LinearLayout(c) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(20), Dp(18), Dp(12), Dp(10));

        var caption = new TextView(c) { Text = title, TextSize = 20 };
        caption.SetTextColor(AndroidTheme.Text(c));
        caption.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        root.AddView(caption);

        Body = new LinearLayout(c) { Orientation = Orientation.Vertical };
        var scroll = new ScrollView(c);
        scroll.AddView(Body);
        root.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, 1f) { TopMargin = Dp(6) });

        _buttons = new LinearLayout(c) { Orientation = Orientation.Horizontal };
        _buttons.SetGravity(GravityFlags.CenterVertical);
        root.AddView(_buttons, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) });

        _dialog.SetContentView(root);
        _dialog.DismissEvent += (_, _) =>
        {
            Open.Remove(this);
            Closed?.Invoke();
            if (!AnyOpen && _afterAll is { } next) { _afterAll = null; next(); }
        };
    }

    private int Dp(float dp) => AndroidTheme.Dp(_context, dp);

    /// <summary>Acción aparte, a la izquierda. No cierra el cuadro.</summary>
    public SocDialog Extra(int icon, string name, Action click)
    {
        var b = AndroidTheme.IconButton(_context, icon, name, AndroidTheme.PrimaryText(_context));
        b.Click += (_, _) => click();
        _buttons.AddView(b, 0);
        return this;
    }

    public void Close() => _dialog.Dismiss();

    private static readonly List<SocDialog> Open = [];
    // Los de una pantalla ya destruida (al girar el móvil) desaparecen sin avisar: no cuentan.
    private static bool AnyOpen { get { Open.RemoveAll(d => d._context is Activity { IsDestroyed: true }); return Open.Count > 0; } }
    private static Action? _afterAll;

    /// <summary>Lo hace ahora o, si hay cuadros abiertos (la guía, las novedades), al cerrarse el último. Null = olvidar lo pendiente.</summary>
    public static void WhenNoneOpen(Action? next)
    {
        if (AnyOpen) _afterAll = next; else next?.Invoke();
    }

    /// <summary>Se ha cerrado, con cualquier botón o con Atrás.</summary>
    public event Action? Closed;

    /// <summary>Enseña el cuadro. <paramref name="accept"/> devuelve si se puede cerrar.</summary>
    public void Show(string acceptName, Func<bool> accept, bool cancel = true, int icon = 0)
    {
        _buttons.AddView(new View(_context), new LinearLayout.LayoutParams(0, 1, 1f));
        if (cancel)
        {
            var no = AndroidTheme.IconButton(_context, Resource.Drawable.ic_close, S.T("Cancelar", "Cancel"), AndroidTheme.SubText(_context));
            no.Click += (_, _) => _dialog.Dismiss();
            _buttons.AddView(no);
        }
        var yes = AndroidTheme.IconButton(_context, icon == 0 ? Resource.Drawable.ic_check : icon, acceptName, Color.White);
        yes.Background = new RippleDrawable(ColorStateList.ValueOf(Color.Argb(0x40, 0xFF, 0xFF, 0xFF)), AndroidTheme.Rounded(AndroidTheme.Primary, Dp(12)), null);
        yes.LayoutParameters = new LinearLayout.LayoutParams(Dp(72), Dp(48)) { LeftMargin = Dp(8), RightMargin = Dp(8) };
        yes.Click += (_, _) => { if (accept()) _dialog.Dismiss(); };
        _buttons.AddView(yes);

        var window = _dialog.Window!;
        window.SetBackgroundDrawable(new InsetDrawable(AndroidTheme.Rounded(AndroidTheme.Surface(_context), Dp(20)), Dp(16)));
        window.SetSoftInputMode(SoftInput.AdjustResize);
        Open.Add(this);
        _dialog.Show();
        window.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
    }

    /// <summary>Lista para elegir una opción; se aplica al tocarla.</summary>
    public void AddChoices(string[] names, int selected, Action<int> chosen)
    {
        var group = new RadioGroup(_context);
        for (int i = 0; i < names.Length; i++)
        {
            var r = new RadioButton(_context) { Id = i + 1, Text = names[i] };
            Style(r);
            group.AddView(r, new RadioGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        }
        if (selected >= 0) group.Check(selected + 1);
        group.CheckedChange += (_, e) => { if (e.CheckedId > 0) chosen(e.CheckedId - 1); };
        Body.AddView(group);
    }

    /// <summary>Un texto del cuadro; los títulos, en índigo y negrita.</summary>
    public TextView AddText(string text, bool heading = false)
    {
        var t = new TextView(_context) { Text = text, TextSize = heading ? 16 : 15 };
        t.SetTextColor(heading ? AndroidTheme.PrimaryText(_context) : AndroidTheme.Text(_context));
        if (heading) t.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        t.SetPadding(0, Dp(heading ? 12 : 2), Dp(8), Dp(4));
        Body.AddView(t);
        return t;
    }

    /// <summary>«Español» y «English» con su bandera; el elegido, relleno.</summary>
    public void AddLanguages(Action<string> chosen)
    {
        var row = new LinearLayout(_context) { Orientation = Orientation.Horizontal };
        foreach (var (code, name, flag) in new[] { ("es", "Español", Resource.Drawable.ic_flag_es), ("en", "English", Resource.Drawable.ic_flag_us) })
        {
            bool active = code == S.Language;
            var b = new TextView(_context) { Text = name, TextSize = 15, Gravity = GravityFlags.Center, CompoundDrawablePadding = Dp(8), Clickable = true, Focusable = true, Selected = active };
            b.SetTextColor(active ? Color.White : AndroidTheme.PrimaryText(_context));
            b.SetCompoundDrawablesRelativeWithIntrinsicBounds(flag, 0, 0, 0);
            b.SetPadding(Dp(12), 0, Dp(12), 0);
            b.SetMinHeight(Dp(48));
            b.Background = active ? AndroidTheme.Rounded(AndroidTheme.Primary, Dp(10)) : AndroidTheme.Rounded(AndroidTheme.Surface(_context), Dp(10), AndroidTheme.Divider(_context), Math.Max(1, Dp(1)));
            b.Click += (_, _) => { if (!active) { _dialog.Dismiss(); chosen(code); } };
            row.AddView(b, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f) { RightMargin = Dp(8), TopMargin = Dp(6) });
        }
        Body.AddView(row);
    }

    /// <summary>Fila con icono que cierra el cuadro y hace algo.</summary>
    public void AddAction(int icon, string name, Action click, bool close = true)
    {
        var row = new TextView(_context) { Text = name, TextSize = 16, Gravity = GravityFlags.CenterVertical, CompoundDrawablePadding = Dp(16) };
        row.SetTextColor(AndroidTheme.Text(_context));
        row.SetCompoundDrawablesRelativeWithIntrinsicBounds(icon, 0, 0, 0);
        row.CompoundDrawableTintList = ColorStateList.ValueOf(AndroidTheme.PrimaryText(_context));
        row.SetMinHeight(Dp(52));
        var ripple = new global::Android.Util.TypedValue();
        _context.Theme!.ResolveAttribute(global::Android.Resource.Attribute.SelectableItemBackground, ripple, true);
        row.SetBackgroundResource(ripple.ResourceId);
        row.Click += (_, _) => { if (close) _dialog.Dismiss(); click(); };
        Body.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
    }

    /// <summary>Colores y alto cómodo de una opción o una casilla de marcar.</summary>
    public void Style(CompoundButton b)
    {
        b.TextSize = 16;
        b.SetTextColor(AndroidTheme.Text(_context));
        b.ButtonTintList = ColorStateList.ValueOf(AndroidTheme.PrimaryText(_context));
        b.SetMinHeight(Dp(48));
    }
}

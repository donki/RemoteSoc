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

    /// <summary>Enseña el cuadro. <paramref name="accept"/> devuelve si se puede cerrar.</summary>
    public void Show(string acceptName, Func<bool> accept, bool cancel = true)
    {
        _buttons.AddView(new View(_context), new LinearLayout.LayoutParams(0, 1, 1f));
        if (cancel)
        {
            var no = AndroidTheme.IconButton(_context, Resource.Drawable.ic_close, S.T("Cancelar", "Cancel"), AndroidTheme.SubText(_context));
            no.Click += (_, _) => _dialog.Dismiss();
            _buttons.AddView(no);
        }
        var yes = AndroidTheme.IconButton(_context, Resource.Drawable.ic_check, acceptName, Color.White);
        yes.Background = new RippleDrawable(ColorStateList.ValueOf(Color.Argb(0x40, 0xFF, 0xFF, 0xFF)), AndroidTheme.Rounded(AndroidTheme.Primary, Dp(12)), null);
        yes.LayoutParameters = new LinearLayout.LayoutParams(Dp(72), Dp(48)) { LeftMargin = Dp(8), RightMargin = Dp(8) };
        yes.Click += (_, _) => { if (accept()) _dialog.Dismiss(); };
        _buttons.AddView(yes);

        var window = _dialog.Window!;
        window.SetBackgroundDrawable(new InsetDrawable(AndroidTheme.Rounded(AndroidTheme.Surface(_context), Dp(20)), Dp(16)));
        window.SetSoftInputMode(SoftInput.AdjustResize);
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

    /// <summary>Fila con icono que cierra el cuadro y hace algo.</summary>
    public void AddAction(int icon, string name, Action click)
    {
        var row = new TextView(_context) { Text = name, TextSize = 16, Gravity = GravityFlags.CenterVertical, CompoundDrawablePadding = Dp(16) };
        row.SetTextColor(AndroidTheme.Text(_context));
        row.SetCompoundDrawablesRelativeWithIntrinsicBounds(icon, 0, 0, 0);
        row.CompoundDrawableTintList = ColorStateList.ValueOf(AndroidTheme.PrimaryText(_context));
        row.SetMinHeight(Dp(52));
        var ripple = new global::Android.Util.TypedValue();
        _context.Theme!.ResolveAttribute(global::Android.Resource.Attribute.SelectableItemBackground, ripple, true);
        row.SetBackgroundResource(ripple.ResourceId);
        row.Click += (_, _) => { _dialog.Dismiss(); click(); };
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

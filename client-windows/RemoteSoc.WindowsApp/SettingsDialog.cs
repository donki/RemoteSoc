using RemoteSoc.Client;

namespace RemoteSoc.WindowsApp;

/// <summary>Ajustes: servidor (una o varias direcciones), claves, nombre del equipo e idioma.</summary>
internal sealed class SettingsDialog : SocDialog
{
    private readonly ClientConfig _cfg;
    private readonly Field _server, _key, _cert, _user, _password, _connection, _alias, _group;
    private readonly ComboBox _language;
    private readonly CheckBox _allowTunnels;

    private SettingsDialog(ClientConfig cfg) : base(L.T("Ajustes de RemoteSoc"), 500, 560)
    {
        _cfg = cfg;
        _server = new Field(L.T("Servidor (varias direcciones separadas por «;»: se usa la primera que conteste)"), cfg.Server, placeholder: "https://192.168.1.10:21114");
        _key = new Field(L.T("Clave de acceso del servidor"), cfg.AccessKey, secret: true);
        _cert = new Field(L.T("Huella SHA-256 del certificado del servidor"), cfg.ServerCertSha256);
        _user = new Field(L.T("Usuario de gestión"), cfg.ApiUser);
        _password = new Field(L.T("Contraseña de gestión"), cfg.ApiPassword, secret: true);
        _connection = new Field(L.T("Contraseña para controlar este equipo"), cfg.ConnectionPassword, secret: true);
        _alias = new Field(L.T("Nombre de este equipo"), cfg.Alias);
        _group = new Field(L.T("Grupo"), cfg.Group);
        _language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Font = Theme.Body,
            BackColor = Theme.Current.PageBackground, ForeColor = Theme.Current.TextPrimary, AccessibleName = L.T("Idioma") };
        _language.Items.AddRange([L.T("Idioma de Windows"), "Español", "English"]);
        _language.SelectedIndex = cfg.Language switch { "es" => 1, "en" => 2, _ => 0 };

        _allowTunnels = new CheckBox { Text = L.T("Permitir túneles: quien controle este equipo podrá llegar a otros de su red"), Checked = cfg.AllowTunnels,
            Height = 48, ForeColor = Theme.Current.TextPrimary, BackColor = Color.Transparent };

        var fields = new List<Control> { _server, _key, _cert };
        if (cfg.IsManager) fields.AddRange([_user, _password]);
        fields.AddRange([_connection, _allowTunnels, _alias, _group, Paragraph(L.T("Idioma"), 400, Theme.Hint, Theme.Current.TextSecondary), _language]);
        Stack([.. fields]);
        AddButton(Glyphs.Save, L.T("Guardar"), ButtonKind.Primary, DialogResult.OK);
        AddButton(Glyphs.Cancel, L.T("Cancelar"), ButtonKind.Outline, DialogResult.Cancel);
        FormClosing += (_, e) => e.Cancel = DialogResult == DialogResult.OK && !HasValidServer();
    }

    private bool HasValidServer()
    {
        if (ServerAddresses.Parse(_server.Box.Text).Count > 0) return true;
        UiHooks.Message(L.T("La dirección del servidor no es válida. Escríbela como https://IP:puerto."), "RemoteSoc", MessageBoxIcon.Warning);
        return false;
    }

    /// <summary>Abre los ajustes; true si se guardaron (hay que reiniciar para aplicarlos).</summary>
    public static bool Edit(ClientConfig cfg)
    {
        using var d = new SettingsDialog(cfg);
        if (UiHooks.ShowDialog(d) != DialogResult.OK) return false;
        cfg.Server = d._server.Box.Text.Trim();
        cfg.AccessKey = d._key.Box.Text.Trim();
        cfg.ServerCertSha256 = d._cert.Box.Text.Trim();
        cfg.ApiUser = d._user.Box.Text.Trim();
        cfg.ApiPassword = d._password.Box.Text;
        cfg.ConnectionPassword = d._connection.Box.Text;
        cfg.AllowTunnels = d._allowTunnels.Checked;
        if (d._alias.Box.Text.Trim() is { Length: > 0 } alias) cfg.Alias = alias;
        cfg.Group = d._group.Box.Text.Trim();
        cfg.Language = d._language.SelectedIndex switch { 1 => "es", 2 => "en", _ => "" };
        cfg.Save();
        return true;
    }
}

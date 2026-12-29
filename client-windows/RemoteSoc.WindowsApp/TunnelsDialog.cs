using System.Diagnostics;
using System.Net.Sockets;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.WindowsApp;

/// <summary>
/// Túneles hacia la red de un equipo (como <c>ssh -L</c>): un puerto de este PC que lleva a equipo:puerto
/// de allí. Quedan guardados y siguen abiertos al cerrar el diálogo, mientras el gestor esté en marcha.
/// </summary>
internal sealed class TunnelsDialog : SocDialog
{
    private const int TextWidth = 440;
    private readonly ClientConfig _cfg;
    private readonly DeviceInfo _device;
    private readonly TunnelManager _tunnels;
    private readonly Func<DeviceInfo, Task<bool>> _connect;
    private readonly Field _target, _port;
    private readonly SocButton _add;
    private readonly FlowLayoutPanel _rows = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent };

    /// <param name="connect">Abre la sesión con el equipo (pide la contraseña y avisa si falla).</param>
    public TunnelsDialog(ClientConfig cfg, DeviceInfo device, TunnelManager tunnels, Func<DeviceInfo, Task<bool>> connect)
        : base(L.T("Túneles por «{0}»", device.Alias), 520, 500)
    {
        _cfg = cfg; _device = device; _tunnels = tunnels; _connect = connect;
        _target = new Field(L.T("Destino en la otra red (equipo:puerto)"), "", placeholder: "192.168.1.20:443");
        _port = new Field(L.T("Puerto en este PC (vacío = el que esté libre)"), "");
        _add = new SocButton(SocMenu.GlyphConnect, L.T("Abrir túnel")) { Name = "AddTunnel", Dock = DockStyle.None };
        _add.Click += async (_, _) => await AddAsync();
        var addRow = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, Padding = new Padding(0, 0, 0, 12) };
        addRow.Controls.Add(_add);
        Stack(Paragraph(L.T("Llega a otros equipos de la red de «{0}» desde este PC, cifrado. Solo se puede usar desde este PC.", device.Alias), TextWidth, color: Theme.Current.TextSecondary),
            _target, _port, addRow, _rows);
        AddButton(Glyphs.Ok, L.T("Cerrar"), ButtonKind.Outline, DialogResult.Cancel);
        ShowRows();
    }

    private IEnumerable<TunnelRule> Rules => _cfg.Tunnels.Where(r => r.DeviceId == _device.DeviceId);
    private TunnelForwarder? OpenFor(TunnelRule r) => _tunnels.Open.FirstOrDefault(f => f.Rule == r);

    private async Task AddAsync()
    {
        if (TunnelRule.ParseTarget(_target.Box.Text) is not { } target)
        {
            Warn(L.T("Escribe el destino como equipo:puerto; por ejemplo, 192.168.1.20:443."));
            return;
        }
        int port = 0;
        if (_port.Box.Text.Trim() is { Length: > 0 } text && (!int.TryParse(text, out port) || port is < 1 or > 65535))
        {
            Warn(L.T("El puerto tiene que ser un número entre 1 y 65535."));
            return;
        }
        if (await OpenAsync(new TunnelRule(_device.DeviceId, target.Host, target.Port, port)) is null || IsDisposed) return;
        _target.Box.Clear(); _port.Box.Clear();
        ShowRows();
    }

    /// <summary>Abre el túnel y lo guarda con el puerto que le ha tocado, para que la próxima vez sea el mismo.</summary>
    private async Task<TunnelForwarder?> OpenAsync(TunnelRule rule)
    {
        _add.Enabled = false;
        try
        {
            if (!await _connect(_device)) return null;
            var open = _tunnels.Add(rule);
            _cfg.Tunnels.RemoveAll(r => r == rule || r == open.Rule);
            _cfg.Tunnels.Add(open.Rule);
            _cfg.Save();
            return open;
        }
        catch (SocketException ex)
        {
            FileLog.Warn($"No se pudo escuchar en el puerto {rule.LocalPort}", ex);
            Warn(L.T("El puerto {0} de este PC ya está en uso. Elige otro o déjalo vacío.", rule.LocalPort));
            return null;
        }
        finally { if (!IsDisposed) _add.Enabled = true; }
    }

    private void ShowRows()
    {
        _rows.SuspendLayout();
        foreach (Control c in _rows.Controls.Cast<Control>().ToList()) c.Dispose();
        foreach (var rule in Rules.ToList()) _rows.Controls.Add(Row(rule));
        _rows.ResumeLayout();
    }

    private TableLayoutPanel Row(TunnelRule rule)
    {
        var open = OpenFor(rule);
        var address = $"127.0.0.1:{rule.LocalPort}";
        var row = new TableLayoutPanel { ColumnCount = 4, Width = LogicalToDeviceUnits(TextWidth), Height = LogicalToDeviceUnits(48), BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 6) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true,
            ForeColor = open is null ? Theme.Current.TextSecondary : Theme.Current.TextPrimary, BackColor = Color.Transparent,
            Text = $"{rule.Host}:{rule.Port}\n{(open is null ? L.T("Cerrado") : L.T("Abierto en {0}", address))}",
        }, 0, 0);

        // Un escritorio remoto se abre directamente; de lo demás se copia la dirección.
        var use = rule.Port == 3389
            ? Small(SocMenu.GlyphRdp, L.T("Escritorio remoto (RDP)"), "Use", () => UiHooks.Start(new ProcessStartInfo("mstsc.exe", $"/v:{address}") { UseShellExecute = true }))
            : Small(SocMenu.GlyphCopy, L.T("Copiar la dirección"), "Use", () => UiHooks.WriteClipboard(address));
        use.Enabled = open is not null;
        row.Controls.Add(use, 1, 0);
        row.Controls.Add(open is null
            ? Small(SocMenu.GlyphConnect, L.T("Abrir túnel"), "Toggle", async () => { if (await OpenAsync(rule) is not null && !IsDisposed) ShowRows(); })
            : Small(Glyphs.Cancel, L.T("Cerrar túnel"), "Toggle", () => { _tunnels.Remove(open); ShowRows(); }), 2, 0);
        row.Controls.Add(Small(Glyphs.Delete, L.T("Borrar túnel"), "Delete", () =>
        {
            if (OpenFor(rule) is { } f) _tunnels.Remove(f);
            _cfg.Tunnels.Remove(rule);
            _cfg.Save();
            ShowRows();
        }), 3, 0);
        return row;
    }

    private static SocButton Small(string glyph, string tip, string name, Action click)
    {
        var b = new SocButton(glyph, kind: ButtonKind.Ghost, tip: tip) { Name = name, BackColor = Theme.Current.CardBackground };
        b.Click += (_, _) => click();
        return b;
    }

    private static void Warn(string text) => UiHooks.Message(text, "RemoteSoc", MessageBoxIcon.Warning);
}

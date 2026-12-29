// =====================================================================================
//  RemoteSoc — el teclado del móvil: de lo que escribe el usuario a los eventos que recibe el equipo
//  remoto, y el aviso de que el clic ha caído en una casilla de texto.
// =====================================================================================

using System.Text;
using RemoteSoc.Client;
using RemoteSoc.Protocol;

namespace RemoteSoc.Tests;

public sealed class RemoteKeyboardTests
{
    private readonly List<InputMessage> _sent = [];
    private readonly RemoteKeyboard _keyboard;
    public RemoteKeyboardTests() => _keyboard = new RemoteKeyboard(_sent.Add);

    [Fact]
    public void CtrlAltSupr_LoReconoceElAgenteYNoSeQuedaNadaPulsado()
    {
        _keyboard.PressSecureAttention();
        var host = new SessionHost();
        Assert.Equal([2], _sent.Select((m, i) => (Yes: host.IsSecureAttention(m), i)).Where(x => x.Yes).Select(x => x.i));
        Assert.All(_sent.GroupBy(m => m.Code), g => Assert.Equal([1, 0], g.Select(m => m.Down)));

        InputMessage Key(int code, int down) => new(RemoteKeyboard.KeyKind, 0, 0, code, down, 0);
        Assert.False(host.IsSecureAttention(Key(RemoteKeyboard.Delete, 1)));   // Supr a secas
        Assert.False(host.IsSecureAttention(Key(0xA2, 1)));
        Assert.False(host.IsSecureAttention(Key(0x23, 1)));                    // Ctrl+Fin
        Assert.False(host.IsSecureAttention(Key(0xA4, 1)));
        Assert.True(host.IsSecureAttention(Key(0x23, 1)));                     // Ctrl+Alt+Fin
    }

    /// <summary>Lo que quedaría escrito en la casilla del equipo remoto.</summary>
    private string Written()
    {
        var text = new StringBuilder();
        foreach (var m in _sent)
        {
            if (m.Kind == RemoteKeyboard.TextKind) text.Append((char)m.Code);
            else if (m is { Code: RemoteKeyboard.Enter, Down: 1 }) text.Append('\n');
            else if (m is { Code: RemoteKeyboard.Backspace, Down: 1 } && text.Length > 0)
                text.Length -= text.Length > 1 && char.IsLowSurrogate(text[^1]) ? 2 : 1;
        }
        return text.ToString();
    }

    [Fact]
    public void Escribe_tildes_enes_y_emojis_tal_cual()
    {
        _keyboard.Commit("Año €");
        _keyboard.Commit("😀\n");
        Assert.Equal("Año €😀\n", Written());
    }

    [Fact]
    public void Al_componer_una_palabra_solo_se_reescribe_lo_que_cambia()
    {
        _keyboard.Compose("ca");
        _keyboard.Compose("cam");
        Assert.Equal(3, _sent.Count);
        _keyboard.Commit("camión ");
        Assert.Equal("camión ", Written());
        Assert.DoesNotContain(_sent, m => m.Code == RemoteKeyboard.Backspace && m.Kind == RemoteKeyboard.KeyKind);
        _keyboard.Compose("teh");
        _keyboard.Commit("the");
        Assert.Equal("camión the", Written());
    }

    [Fact]
    public void Un_emoji_se_cambia_entero_y_lo_terminado_no_se_toca()
    {
        _keyboard.Compose("😀");
        _keyboard.Compose("😁");
        Assert.Equal("😁", Written());
        _keyboard.FinishComposing();
        _keyboard.Commit("a");
        Assert.Equal("😁a", Written());
    }

    [Fact]
    public void Borra_a_los_dos_lados_del_cursor()
    {
        _keyboard.DeleteAround(2, 1);
        Assert.Equal([RemoteKeyboard.Backspace, RemoteKeyboard.Backspace, RemoteKeyboard.Delete], _sent.Where(m => m.Down == 1).Select(m => m.Code));
        Assert.Equal(6, _sent.Count);
    }

    [Fact]
    public void Control_se_pulsa_antes_y_se_suelta_despues()
    {
        _keyboard.PressKey('C', control: true);
        Assert.Equal([(RemoteKeyboard.Control, 1), ('C', 1), ('C', 0), (RemoteKeyboard.Control, 0)], _sent.Select(m => (m.Code, m.Down)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task El_aviso_de_casilla_de_texto_va_y_vuelve(bool editable)
    {
        var ms = new MemoryStream();
        await new SessionChannel(ms).SendTextFocusAsync(editable);
        ms.Position = 0;
        var m = await new SessionChannel(ms).ReadAsync();
        Assert.Equal(SessionMessageType.TextFocus, m!.Value.Type);
        Assert.Equal(24, (int)m.Value.Type);
        Assert.Equal(editable, SessionChannel.ParseTextFocus(m.Value.Payload));
    }
}

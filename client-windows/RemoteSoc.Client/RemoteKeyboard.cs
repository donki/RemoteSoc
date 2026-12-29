using System.Text;
using RemoteSoc.Protocol;

namespace RemoteSoc.Client;

/// <summary>
/// Convierte lo que se escribe en el teclado del móvil en eventos para el equipo remoto. El texto viaja
/// carácter a carácter en Unicode: no depende de la distribución de teclado de ninguno de los dos.
/// Los teclados que componen palabras corrigen lo ya escrito: aquí se borra y se reescribe solo lo que cambia.
/// </summary>
public sealed class RemoteKeyboard(Action<InputMessage> send)
{
    public const int KeyKind = 2;
    /// <summary>Code = unidad UTF-16; pulsa y suelta en un solo mensaje.</summary>
    public const int TextKind = 4;

    public const int Backspace = 0x08, Tab = 0x09, Enter = 0x0D, Control = 0x11, Delete = 0x2E;

    private string _composing = "";

    /// <summary>La palabra a medio escribir pasa a ser <paramref name="text"/>.</summary>
    public void Compose(string text)
    {
        int same = 0;
        while (same < text.Length && same < _composing.Length && text[same] == _composing[same]) same++;
        if (same > 0 && char.IsHighSurrogate(text[same - 1])) same--;   // un emoji no se parte por la mitad
        for (int i = _composing[same..].EnumerateRunes().Count(); i > 0; i--) Press(Backspace);
        Type(text[same..]);
        _composing = text;
    }

    /// <summary>Texto definitivo, que sustituye a la palabra a medio escribir.</summary>
    public void Commit(string text)
    {
        Compose(text);
        _composing = "";
    }

    public void FinishComposing() => _composing = "";

    /// <summary>Borra alrededor del cursor.</summary>
    public void DeleteAround(int before, int after)
    {
        _composing = "";
        for (int i = 0; i < before; i++) Press(Backspace);
        for (int i = 0; i < after; i++) Press(Delete);
    }

    /// <summary>Pulsa y suelta una tecla (código virtual de Windows), con Control si se pide.</summary>
    public void Press(int virtualKey, bool control = false)
    {
        if (control) send(new InputMessage(KeyKind, 0, 0, Control, 1, 0));
        send(new InputMessage(KeyKind, 0, 0, virtualKey, 1, 0));
        send(new InputMessage(KeyKind, 0, 0, virtualKey, 0, 0));
        if (control) send(new InputMessage(KeyKind, 0, 0, Control, 0, 0));
    }

    /// <summary>Ctrl+Alt+Supr. Windows solo la acepta si el equipo se ofrece como servicio.</summary>
    public void PressSecureAttention()
    {
        const int alt = 0x12;
        send(new InputMessage(KeyKind, 0, 0, Control, 1, 0));
        send(new InputMessage(KeyKind, 0, 0, alt, 1, 0));
        Press(Delete);
        send(new InputMessage(KeyKind, 0, 0, alt, 0, 0));
        send(new InputMessage(KeyKind, 0, 0, Control, 0, 0));
    }

    /// <summary>Una tecla suelta del teclado: lo que se estaba componiendo se da por escrito.</summary>
    public void PressKey(int virtualKey, bool control = false)
    {
        _composing = "";
        Press(virtualKey, control);
    }

    private void Type(string text)
    {
        foreach (char c in text)
        {
            if (c == '\n') Press(Enter);
            else if (c == '\t') Press(Tab);
            else if (c != '\r') send(new InputMessage(TextKind, 0, 0, c, 1, 0));
        }
    }
}

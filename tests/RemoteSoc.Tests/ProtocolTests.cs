// =====================================================================================
//  RemoteSoc — Suite de tests: ProtocolTests
// -------------------------------------------------------------------------------------
//  QUÉ SE PRUEBA (RemoteSoc.Protocol, sin red)
//    · RelayProtocol: trama de handshake de 22 bytes, magic, versión, rol, token y rechazos.
//    · SessionChannel: framing [longitud BE][tipo][payload], cada tipo de mensaje byte a byte,
//      tramas truncadas, longitudes inválidas, lecturas troceadas, escrituras concurrentes y
//      payloads corruptos.
//    · AppVersion: comparación de versiones con componentes ausentes y basura.
// =====================================================================================

using System.Buffers.Binary;
using System.Text;
using RemoteSoc.Protocol;

namespace RemoteSoc.Tests;

public sealed class RelayProtocolTests
{
    private static readonly byte[] Token = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();

    [Theory]
    [InlineData(RelayProtocol.Role.Controller, 0)]
    [InlineData(RelayProtocol.Role.Agent, 1)]
    public void Handshake_has_the_documented_layout(RelayProtocol.Role role, byte roleByte)
    {
        var hs = RelayProtocol.BuildHandshake(role, Token);

        Assert.Equal(22, RelayProtocol.HandshakeSize);
        Assert.Equal(RelayProtocol.HandshakeSize, hs.Length);
        Assert.Equal("RSOC"u8.ToArray(), hs[..4]);
        Assert.Equal(RelayProtocol.Version, hs[4]);
        Assert.Equal(roleByte, hs[5]);
        Assert.Equal(Token, hs[6..]);
    }

    [Theory]
    [InlineData(RelayProtocol.Role.Controller)]
    [InlineData(RelayProtocol.Role.Agent)]
    public void Handshake_round_trips(RelayProtocol.Role role)
    {
        var hs = RelayProtocol.BuildHandshake(role, Token);
        Assert.True(RelayProtocol.TryParseHandshake(hs, out var r, out var t));
        Assert.Equal(role, r);
        Assert.Equal(Token, t);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(17)]
    public void Build_rejects_tokens_of_wrong_size(int size)
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            RelayProtocol.BuildHandshake(RelayProtocol.Role.Agent, new byte[size]));
        Assert.Equal("token", ex.ParamName);
    }

    [Fact]
    public void Parse_rejects_truncated_frames()
    {
        var hs = RelayProtocol.BuildHandshake(RelayProtocol.Role.Agent, Token);
        for (int n = 0; n < hs.Length; n++)
        {
            Assert.False(RelayProtocol.TryParseHandshake(hs.AsSpan(0, n), out var role, out var token));
            Assert.Equal(default, role);
            Assert.Empty(token);
        }
    }

    [Fact]
    public void Parse_rejects_bad_magic_and_version()
    {
        var hs = RelayProtocol.BuildHandshake(RelayProtocol.Role.Agent, Token);
        var badMagic = (byte[])hs.Clone(); badMagic[0] = (byte)'X';
        var badVersion = (byte[])hs.Clone(); badVersion[4] = 2;

        Assert.False(RelayProtocol.TryParseHandshake(badMagic, out _, out _));
        Assert.False(RelayProtocol.TryParseHandshake(badVersion, out _, out _));
    }

    [Fact]
    public void Parse_ignores_trailing_bytes()
    {
        var hs = RelayProtocol.BuildHandshake(RelayProtocol.Role.Controller, Token)
            .Concat(new byte[] { 0xFF, 0xFF }).ToArray();
        Assert.True(RelayProtocol.TryParseHandshake(hs, out var role, out var token));
        Assert.Equal(RelayProtocol.Role.Controller, role);
        Assert.Equal(Token, token);
    }
}

public sealed class SessionChannelTests
{
    private static async Task<(SessionMessageType Type, byte[] Payload)> RoundTrip(Func<SessionChannel, ValueTask> send)
    {
        var ms = new MemoryStream();
        await send(new SessionChannel(ms));
        ms.Position = 0;
        var msg = await new SessionChannel(ms).ReadAsync();
        Assert.NotNull(msg);
        Assert.Null(await new SessionChannel(ms).ReadAsync()); // no queda nada detrás
        return msg!.Value;
    }

    [Fact]
    public async Task Frame_header_is_big_endian_length_then_type()
    {
        var ms = new MemoryStream();
        await new SessionChannel(ms).SendVideoConfigAsync(new VideoConfig(0x01020304, 7));
        var bytes = ms.ToArray();

        Assert.Equal(5 + 8, bytes.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 8, (byte)SessionMessageType.VideoConfig }, bytes[..5]);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 0, 0, 0, 7 }, bytes[5..]);
    }

    [Fact]
    public void Message_type_codes_are_stable()
    {
        // Son parte del protocolo en la red: cambiarlos rompe clientes ya instalados.
        Assert.Equal(1, (byte)SessionMessageType.VideoConfig);
        Assert.Equal(2, (byte)SessionMessageType.VideoFrame);
        Assert.Equal(3, (byte)SessionMessageType.Input);
        Assert.Equal(4, (byte)SessionMessageType.ClipboardText);
        Assert.Equal(5, (byte)SessionMessageType.FileOffer);
        Assert.Equal(6, (byte)SessionMessageType.FileChunk);
        Assert.Equal(7, (byte)SessionMessageType.FileEnd);
        Assert.Equal(8, (byte)SessionMessageType.MonitorInfo);
        Assert.Equal(9, (byte)SessionMessageType.SelectMonitor);
        Assert.Equal(10, (byte)SessionMessageType.SetQuality);
    }

    [Theory]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(-1, 0)]
    [InlineData(3840, 2160)]
    public async Task VideoConfig_round_trips_extremes(int w, int h)
    {
        var (type, p) = await RoundTrip(c => c.SendVideoConfigAsync(new VideoConfig(w, h)));
        Assert.Equal(SessionMessageType.VideoConfig, type);
        Assert.Equal(new VideoConfig(w, h), SessionChannel.ParseVideoConfig(p));
    }

    [Theory]
    [InlineData(true, long.MaxValue)]
    [InlineData(false, long.MinValue)]
    [InlineData(false, 0L)]
    public async Task VideoFrame_round_trips(bool key, long ts)
    {
        byte[] data = key ? [0xFF, 0xD8, 0xFF] : [];
        var (type, p) = await RoundTrip(c => c.SendVideoFrameAsync(new VideoFrame(key, ts, data)));
        Assert.Equal(SessionMessageType.VideoFrame, type);
        Assert.Equal(9 + data.Length, p.Length);
        var vf = SessionChannel.ParseVideoFrame(p);
        Assert.Equal(key, vf.KeyFrame);
        Assert.Equal(ts, vf.TimestampQpc);
        Assert.Equal(data, vf.Encoded);
    }

    [Fact]
    public void VideoFrame_keyframe_flag_only_accepts_one()
    {
        var p = new byte[9]; p[0] = 2;
        Assert.False(SessionChannel.ParseVideoFrame(p).KeyFrame);
    }

    [Fact]
    public async Task Input_round_trips_negative_values()
    {
        var m = new InputMessage(-1, int.MinValue, int.MaxValue, 0x5A, 0, -120);
        var (type, p) = await RoundTrip(c => c.SendInputAsync(m));
        Assert.Equal(SessionMessageType.Input, type);
        Assert.Equal(24, p.Length);
        Assert.Equal(m, SessionChannel.ParseInput(p));
    }

    [Theory]
    [InlineData("")]
    [InlineData("línea 1\r\nlínea 2 😀 中文")]
    public async Task Clipboard_round_trips_utf8(string text)
    {
        var (type, p) = await RoundTrip(c => c.SendClipboardTextAsync(text));
        Assert.Equal(SessionMessageType.ClipboardText, type);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), p.Length);
        Assert.Equal(text, SessionChannel.ParseClipboardText(p));
    }

    [Fact]
    public async Task FileOffer_round_trips_unicode_names_and_large_lengths()
    {
        var (type, p) = await RoundTrip(c => c.SendFileOfferAsync(int.MaxValue, "año €.txt", long.MaxValue));
        Assert.Equal(SessionMessageType.FileOffer, type);
        Assert.Equal((int.MaxValue, "año €.txt", long.MaxValue), SessionChannel.ParseFileOffer(p));
    }

    [Fact]
    public async Task FileChunk_sends_only_count_bytes()
    {
        byte[] buf = [1, 2, 3, 4, 5, 6];
        var (type, p) = await RoundTrip(c => c.SendFileChunkAsync(3, buf, 2));
        Assert.Equal(SessionMessageType.FileChunk, type);
        var (id, data) = SessionChannel.ParseFileChunk(p);
        Assert.Equal(3, id);
        Assert.Equal(new byte[] { 1, 2 }, data);
    }

    [Fact]
    public async Task FileChunk_can_be_empty()
    {
        var (_, p) = await RoundTrip(c => c.SendFileChunkAsync(9, [], 0));
        Assert.Equal((9, Array.Empty<byte>()), SessionChannel.ParseFileChunk(p));
    }

    [Fact]
    public async Task FileEnd_MonitorInfo_SelectMonitor_round_trip()
    {
        var (t1, p1) = await RoundTrip(c => c.SendFileEndAsync(-5));
        Assert.Equal(SessionMessageType.FileEnd, t1);
        Assert.Equal(-5, SessionChannel.ParseFileEnd(p1));

        var (t2, p2) = await RoundTrip(c => c.SendMonitorInfoAsync(3, 2));
        Assert.Equal(SessionMessageType.MonitorInfo, t2);
        Assert.Equal((3, 2), SessionChannel.ParseMonitorInfo(p2));

        var (t3, p3) = await RoundTrip(c => c.SendSelectMonitorAsync(1));
        Assert.Equal(SessionMessageType.SelectMonitor, t3);
        Assert.Equal(1, SessionChannel.ParseSelectMonitor(p3));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(100, true)]
    public async Task SetQuality_round_trips(int q, bool gray)
    {
        var (type, p) = await RoundTrip(c => c.SendSetQualityAsync(q, gray));
        Assert.Equal(SessionMessageType.SetQuality, type);
        Assert.Equal((q, gray), SessionChannel.ParseSetQuality(p));
    }

    [Fact]
    public void SetQuality_without_grayscale_byte_means_color()
    {
        // Compatibilidad con un emisor que solo mande la calidad (4 bytes).
        var p = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(p, 70);
        Assert.Equal((70, false), SessionChannel.ParseSetQuality(p));
    }

    [Fact]
    public async Task Several_messages_are_read_in_order()
    {
        var ms = new MemoryStream();
        var w = new SessionChannel(ms);
        for (int i = 0; i < 20; i++) await w.SendSelectMonitorAsync(i);
        ms.Position = 0;
        var r = new SessionChannel(ms);
        for (int i = 0; i < 20; i++)
            Assert.Equal(i, SessionChannel.ParseSelectMonitor((await r.ReadAsync())!.Value.Payload));
        Assert.Null(await r.ReadAsync());
    }

    [Fact]
    public async Task Read_survives_one_byte_at_a_time()
    {
        var ms = new MemoryStream();
        await new SessionChannel(ms).SendClipboardTextAsync("trozos");
        await new SessionChannel(ms).SendMonitorInfoAsync(2, 1);

        var r = new SessionChannel(new TrickleStream(ms.ToArray()));
        Assert.Equal("trozos", SessionChannel.ParseClipboardText((await r.ReadAsync())!.Value.Payload));
        Assert.Equal((2, 1), SessionChannel.ParseMonitorInfo((await r.ReadAsync())!.Value.Payload));
        Assert.Null(await r.ReadAsync());
    }

    [Fact]
    public async Task Empty_stream_reads_as_closed()
    {
        Assert.Null(await new SessionChannel(new MemoryStream()).ReadAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Truncated_header_reads_as_closed(int bytes)
    {
        var ms = new MemoryStream(new byte[] { 0, 0, 0, 4, 3 }[..bytes]);
        Assert.Null(await new SessionChannel(ms).ReadAsync());
    }

    [Fact]
    public async Task Truncated_payload_reads_as_closed()
    {
        var frame = new byte[] { 0, 0, 0, 10, (byte)SessionMessageType.ClipboardText, 1, 2, 3 };
        Assert.Null(await new SessionChannel(new MemoryStream(frame)).ReadAsync());
    }

    [Fact]
    public async Task Zero_length_payload_is_a_valid_message()
    {
        var frame = new byte[] { 0, 0, 0, 0, (byte)SessionMessageType.ClipboardText };
        var msg = await new SessionChannel(new MemoryStream(frame)).ReadAsync();
        Assert.Equal(SessionMessageType.ClipboardText, msg!.Value.Type);
        Assert.Empty(msg.Value.Payload);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(64 * 1024 * 1024 + 1)]
    [InlineData(int.MaxValue)]
    public async Task Invalid_lengths_are_rejected_without_allocating(int len)
    {
        var frame = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(frame, len);
        frame[4] = (byte)SessionMessageType.VideoFrame;
        var ex = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await new SessionChannel(new MemoryStream(frame)).ReadAsync());
        Assert.Contains(len.ToString(), ex.Message);
    }

    [Fact]
    public async Task Maximum_length_is_accepted()
    {
        const int max = 64 * 1024 * 1024;
        var frame = new byte[5 + max];
        BinaryPrimitives.WriteInt32BigEndian(frame, max);
        frame[4] = (byte)SessionMessageType.FileChunk;
        var msg = await new SessionChannel(new MemoryStream(frame)).ReadAsync();
        Assert.Equal(max, msg!.Value.Payload.Length);
    }

    [Fact]
    public async Task Unknown_types_are_passed_through_for_the_caller_to_ignore()
    {
        var frame = new byte[] { 0, 0, 0, 1, 200, 42 };
        var msg = await new SessionChannel(new MemoryStream(frame)).ReadAsync();
        Assert.Equal((SessionMessageType)200, msg!.Value.Type);
        Assert.Equal(new byte[] { 42 }, msg.Value.Payload);
    }

    [Fact]
    public async Task Concurrent_senders_never_interleave_frames()
    {
        var ms = new MemoryStream();
        var ch = new SessionChannel(ms);
        var big = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();

        await Task.WhenAll(
            Task.Run(async () => { for (int i = 0; i < 200; i++) await ch.SendFileChunkAsync(1, big, big.Length); }),
            Task.Run(async () => { for (int i = 0; i < 200; i++) await ch.SendClipboardTextAsync("texto " + i); }),
            Task.Run(async () => { for (int i = 0; i < 200; i++) await ch.SendInputAsync(new InputMessage(i, i, i, i, i, i)); }));

        ms.Position = 0;
        var r = new SessionChannel(ms);
        int chunks = 0, clips = 0, inputs = 0;
        while (await r.ReadAsync() is { } m)
        {
            switch (m.Type)
            {
                case SessionMessageType.FileChunk:
                    Assert.Equal(big, SessionChannel.ParseFileChunk(m.Payload).Data); chunks++; break;
                case SessionMessageType.ClipboardText:
                    Assert.StartsWith("texto ", SessionChannel.ParseClipboardText(m.Payload)); clips++; break;
                case SessionMessageType.Input:
                    var inp = SessionChannel.ParseInput(m.Payload);
                    Assert.Equal(inp.Kind, inp.Wheel); inputs++; break;
                default:
                    Assert.Fail($"Tipo inesperado {m.Type}");
                    break;
            }
        }
        Assert.Equal((200, 200, 200), (chunks, clips, inputs));
    }

    [Fact]
    public async Task Cancelled_send_writes_nothing()
    {
        var ms = new MemoryStream();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await new SessionChannel(ms).SendFileEndAsync(1, cts.Token));
        Assert.Equal(0, ms.Length);
    }

    // --- Payloads corruptos: los parsers lanzan (no devuelven basura); el bucle de sesión cae. ---

    [Fact]
    public void Short_payloads_throw()
    {
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseInput(new byte[23]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseVideoConfig(new byte[7]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseVideoFrame(new byte[8]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseFileEnd(new byte[3]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseMonitorInfo(new byte[7]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseSelectMonitor([]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseSetQuality(new byte[3]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseFileChunk(new byte[3]));
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseFileOffer(new byte[15]));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(-1)]
    public void FileOffer_with_lying_name_length_throws(int nameLen)
    {
        var p = new byte[16 + 3];
        BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(12), nameLen);
        Assert.ThrowsAny<ArgumentException>(() => SessionChannel.ParseFileOffer(p));
    }
}

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("2026.09.29.1", "2026.09.27.1", 1)]
    [InlineData("2026.09.27.1", "2026.09.29.1", -1)]
    [InlineData("2026.9.27.1", "2026.09.27.01", 0)]      // ceros a la izquierda
    [InlineData("1.2", "1.2.0.0", 0)]                     // componentes ausentes = 0
    [InlineData("1.10", "1.9", 1)]                        // numérico, no alfabético
    [InlineData("1.2.3-beta", "1.2.3", 0)]                // sufijos ignorados
    [InlineData("1.2.3+build.7", "1.2.3", 0)]
    [InlineData(" 1.2.3 ", "1.2.3", 0)]
    [InlineData("1.2.3.4.5", "1.2.3.4", 0)]               // solo cuentan 4 componentes
    [InlineData("basura", "0.0.0.0", 0)]
    [InlineData(null, "", 0)]
    [InlineData(null, "0.0.0.1", -1)]
    [InlineData("1.x.3", "1.0.3", 0)]
    public void Compare_orders_versions(string? a, string? b, int sign)
    {
        Assert.Equal(sign, Math.Sign(AppVersion.Compare(a, b)));
        Assert.Equal(-sign, Math.Sign(AppVersion.Compare(b, a)));
    }

    [Fact]
    public void IsNewer_is_strict()
    {
        Assert.True(AppVersion.IsNewer("2026.09.29.2", "2026.09.29.1"));
        Assert.False(AppVersion.IsNewer("2026.09.29.1", "2026.09.29.1"));
        Assert.False(AppVersion.IsNewer("2026.09.29.0", "2026.09.29.1"));
        Assert.False(AppVersion.IsNewer(null, null));
    }

    [Fact]
    public void Current_is_a_date_version()
    {
        var parts = AppVersion.Current.Split('.');
        Assert.Equal(4, parts.Length);
        Assert.All(parts, p => Assert.True(int.TryParse(p, out _)));
        var date = new DateOnly(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
        Assert.True(date.Year >= 2026);
        Assert.True(int.Parse(parts[3]) >= 1);
    }
}

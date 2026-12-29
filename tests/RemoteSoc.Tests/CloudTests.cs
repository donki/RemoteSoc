// =====================================================================================
//  RemoteSoc — configuración en la nube: cifrado, entrada OAuth con un navegador simulado y los
//  dos servicios (Google Drive y OneDrive) con respuestas de prueba. Sin red ni cuentas.
// =====================================================================================

using System.Net;
using System.Security.Cryptography;
using System.Text;
using RemoteSoc.Client;
using RemoteSoc.WindowsApp;
using Xunit;

namespace RemoteSoc.Tests;

public sealed class CloudTests
{
    private const string Phrase = "una frase larga";

    /// <summary>Drive, OneDrive y los dos servidores de tokens, con un fichero en memoria.</summary>
    private sealed class FakeCloud : HttpMessageHandler
    {
        public string? File; public int Tokens; public string Scope = "openid drive.appdata https://www.googleapis.com/auth/drive.appdata Files.ReadWrite.AppFolder";
        public HttpStatusCode? Fail; public string? Challenge; public readonly List<string> Forms = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var url = r.RequestUri!.AbsoluteUri; var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            HttpResponseMessage Ok(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s) };
            if (url.EndsWith("/token", StringComparison.Ordinal))
            {
                Forms.Add(body); Tokens++;
                var id = Convert.ToBase64String("{\"email\":\"yo@prueba\"}"u8.ToArray()).TrimEnd('=');
                return Ok($$"""{"access_token":"A{{Tokens}}","refresh_token":"R","expires_in":3600,"scope":"{{Scope}}","id_token":"x.{{id}}.y"}""");
            }
            Assert.Equal($"A{Tokens}", r.Headers.Authorization!.Parameter);
            if (Fail is { } f) return new(f) { Content = new StringContent("{}") };
            if (r.Method == HttpMethod.Get && (url.EndsWith("alt=media", StringComparison.Ordinal) || url.EndsWith("/items/1/content", StringComparison.Ordinal))) return Ok(File!);
            if (r.Method == HttpMethod.Get && url.Contains("googleapis", StringComparison.Ordinal)) return Ok(File is null ? """{"files":[]}""" : """{"files":[{"id":"1"}]}""");
            if (r.Method == HttpMethod.Get) return File is null ? new(HttpStatusCode.NotFound) : Ok("""{"id":"1"}""");
            File = r.Content is MultipartContent m ? await m.Last().ReadAsStringAsync(ct) : body;
            return Ok("{}");
        }
    }

    private static CloudProvider Provider(bool google) => google ? CloudProvider.ForGoogle("id", "s") : CloudProvider.ForMicrosoft("id");

    /// <summary>El «navegador»: contesta en la dirección de vuelta.</summary>
    private static CloudAccount Account(FakeCloud cloud, bool google, Func<string, string>? answer = null) => new(new HttpClient(cloud), Provider(google), url =>
    {
        var q = url.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        cloud.Challenge = q["code_challenge"];
        _ = Task.Run(async () =>
        {
            using var http = new HttpClient();
            // Otro programa del equipo que pruebe con un state inventado no cuela.
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(q["redirect_uri"] + "?code=malo&state=otro")).StatusCode);
            await http.GetAsync(q["redirect_uri"] + (answer?.Invoke(q["state"]) ?? $"?code=c%2Fd&state={q["state"]}"));
        });
    });

    private static ClientConfig Config(string id, string role = ClientRole.Manager) => new()
    {
        DeviceId = id, Role = role, Alias = "alias " + id, Server = "https://s", AccessKey = "ak", ApiUser = role == ClientRole.Manager ? "u" : "", ApiPassword = role == ClientRole.Manager ? "p" : "",
        ConnectionPassword = "c-" + id, Tunnels = role == ClientRole.Manager ? [new("X", "nas", 443, 5000)] : [],
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Se_entra_se_guarda_y_se_recupera_en_otro_equipo(bool google)
    {
        var cloud = new FakeCloud();
        var account = Account(cloud, google);
        await account.SignInAsync();
        Assert.Equal("yo@prueba", account.Tokens!.Email);
        var form = cloud.Forms[0].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal("c/d", form["code"]);
        Assert.Equal(cloud.Challenge, Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_'));

        var fresh = new ClientConfig { DeviceId = "B" };
        Assert.False(await new CloudConfig(fresh, account).RestoreAsync(Phrase));     // aún no hay nada
        await new CloudConfig(Config("A"), account).SaveAsync(Phrase);
        Assert.DoesNotContain("c-A", cloud.File!, StringComparison.Ordinal);

        Assert.True(await new CloudConfig(fresh, account).RestoreAsync(Phrase));
        Assert.Equal(("https://s", "ak", "u", "p"), (fresh.Server, fresh.AccessKey, fresh.ApiUser, fresh.ApiPassword));
        Assert.Single(fresh.Tunnels);
        Assert.Equal("", fresh.ConnectionPassword);      // lo propio de A no pasa a B

        // Un remoto guarda lo suyo sin borrar lo de los gestores.
        await new CloudConfig(Config("C", ClientRole.Remote), account).SaveAsync(Phrase);
        var again = new ClientConfig { DeviceId = "A" };
        await new CloudConfig(again, account).RestoreAsync(Phrase);
        Assert.Equal(("u", "c-A", "alias A", 1), (again.ApiUser, again.ConnectionPassword, again.Alias, again.Tunnels.Count));
    }

    [Fact]
    public async Task Con_otra_frase_no_se_abre_ni_se_pisa_lo_guardado()
    {
        var cloud = new FakeCloud(); var account = Account(cloud, true); await account.SignInAsync();
        await new CloudConfig(Config("A"), account).SaveAsync(Phrase);
        var before = cloud.File;
        await Assert.ThrowsAnyAsync<CryptographicException>(() => new CloudConfig(Config("B"), account).SaveAsync("otra frase cualquiera"));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => new CloudConfig(Config("B"), account).RestoreAsync("otra frase cualquiera"));
        Assert.Equal(before, cloud.File);
    }

    [Fact]
    public async Task Los_errores_se_cuentan_y_el_token_se_renueva()
    {
        var cloud = new FakeCloud(); var account = Account(cloud, false); await account.SignInAsync();
        account.Tokens = account.Tokens! with { ExpiresAt = DateTimeOffset.UtcNow };
        Assert.Null(await account.DownloadAsync());
        Assert.Contains("grant_type=refresh_token", cloud.Forms[1], StringComparison.Ordinal);
        cloud.Fail = HttpStatusCode.Forbidden;
        Assert.True((await Assert.ThrowsAsync<CloudException>(() => account.DownloadAsync())).SignInAgain);
        cloud.Fail = HttpStatusCode.InsufficientStorage;
        Assert.False((await Assert.ThrowsAsync<CloudException>(() => account.UploadAsync("x"))).SignInAgain);

        await Assert.ThrowsAsync<CloudException>(() => Account(new FakeCloud { Scope = "openid" }, true).SignInAsync());     // casilla del permiso desmarcada
        await Assert.ThrowsAsync<CloudException>(() => Account(new FakeCloud(), true, s => $"?error=access_denied&state={s}").SignInAsync());
    }

    [Fact]
    public void El_cifrado_detecta_cualquier_cambio()
    {
        var stored = ConfigVault.Encrypt("secreto ñ", Phrase);
        Assert.Equal("secreto ñ", ConfigVault.Decrypt(stored.ReplaceLineEndings("\r\n"), Phrase));
        Assert.NotEqual(stored, ConfigVault.Encrypt("secreto ñ", Phrase));
        foreach (var bad in new[] { "", "socconf1\n{}\nAAAA", stored.Replace("\"Iterations\":3", "\"Iterations\":2"), stored.Replace("65536", "2147483647"), stored[..^8] })
            Assert.ThrowsAny<CryptographicException>(() => ConfigVault.Decrypt(bad, Phrase));
    }
}

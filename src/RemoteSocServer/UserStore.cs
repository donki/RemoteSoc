using System.Security.Cryptography;
using System.Text.Json;
using RemoteSoc.Protocol;

namespace RemoteSocServer;

/// <summary>
/// Las personas que entran en la web y en los programas, cada una con su contraseña y su código de un solo uso. Las
/// contraseñas que da el servidor se generan al azar, se enseñan una sola vez y solo se guardan derivadas (PBKDF2) en un
/// fichero junto al servidor. Mientras no haya ninguna, la web solo contesta a la red propia y se entra con la cuenta de la configuración.
/// <para>El secreto de los códigos se crea la primera vez que se entra y se guarda cifrado con la contraseña: el fichero
/// solo no sirve para calcular códigos, y quien estrena contraseña vuelve a ponerlo.</para>
/// </summary>
internal sealed class UserStore(string path, TimeProvider? time = null)
{
    /// <summary>La primera cuenta, la que se crea o recupera desde el propio servidor.</summary>
    public const string Admin = "admin";
    public const string FileName = "remotesoc-web-admin.json";   // de cuando solo había una cuenta
    public const int MinPassword = 12;
    private const int Rounds = 210_000, HashSize = 64, MaxName = 32;
    private const string Alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // sin las que se confunden
    private static readonly TimeSpan SetupLifetime = TimeSpan.FromMinutes(10);

    private sealed record Stored(string Name, bool IsAdmin, bool Enabled, string Salt, string Hash, int Rounds, string? Totp = null, long LastStep = 0);

    private sealed record Book(List<Stored> Users, bool SharedAccount);

    /// <summary>Lo que se enseña de cada cuenta.</summary>
    public sealed record User(string Name, bool IsAdmin, bool Enabled, bool HasCode);

    /// <summary>Qué pasa al intentar entrar.</summary>
    public enum SignIn { Wrong, NeedsCode, NeedsSetup, WrongCode, Ok }

    /// <summary>Qué pasa al cambiar una cuenta.</summary>
    public enum Change { Ok, NotFound, BadName, Exists, LastAdmin }

    private readonly TimeProvider _clock = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    // Enseñados y aún sin confirmar, por la sal de su contraseña.
    private readonly Dictionary<string, (byte[] Secret, DateTimeOffset Until)> _setups = [];

    /// <summary>Junto al servidor, o donde diga Web:AdminFile.</summary>
    public static UserStore From(IConfiguration config, TimeProvider? time = null) =>
        new(PathFrom(config), time);

    public static string PathFrom(IConfiguration config) =>
        config["Web:AdminFile"] is { Length: > 0 } other ? other : Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>¿Hay cuentas? Un fichero dañado cuenta como que sí: la cuenta de la configuración no vuelve a valer.</summary>
    public bool Exists => File.Exists(path);

    /// <summary>¿Puede entrar en la lista la cuenta de la configuración, la que comparten los programas anteriores a los usuarios? No pide código.</summary>
    public bool SharedAccount => !Exists || Load() is { SharedAccount: true };

    public void AllowSharedAccount(bool allowed)
    {
        lock (_lock) if (Load() is { } b) Save(b with { SharedAccount = allowed });
    }

    public IReadOnlyList<User> List() => Load() is { } b ? [.. b.Users.Select(View)] : [];

    public User? Find(string? name) => Get(Load(), name) is { } s ? View(s) : null;

    /// <summary>Cambia con cada contraseña nueva: las sesiones abiertas con la anterior dejan de valer. Null si no puede entrar.</summary>
    public string? Stamp(string name) => Get(Load(), name) is { Enabled: true } s ? s.Salt : null;

    private static User View(Stored s) => new(s.Name, s.IsAdmin, s.Enabled, s.Totp is not null);

    private static Stored? Get(Book? b, string? name) => b?.Users.Find(u => u.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    // --- Cuentas ---

    /// <summary>Contraseña nueva para «admin», que se crea si no está y recupera sus permisos. Es la salida de quien se ha quedado fuera.</summary>
    public string NewAdminPassword()
    {
        lock (_lock)
        {
            var b = Load() ?? new Book([], false);
            var (fresh, password) = Create(Admin, isAdmin: true);
            Save(With(b, fresh));
            return password;
        }
    }

    /// <summary>Da de alta una cuenta y devuelve su contraseña: no se puede volver a leer.</summary>
    public (Change Result, string? Password) Add(string? name, bool isAdmin)
    {
        name = (name ?? "").Trim();
        if (name.Length is 0 or > MaxName || !name.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '@')) return (Change.BadName, null);
        lock (_lock)
        {
            if (Load() is not { } b) return (Change.NotFound, null);
            if (Get(b, name) is not null) return (Change.Exists, null);
            var (fresh, password) = Create(name, isAdmin);
            Save(With(b, fresh));
            return (Change.Ok, password);
        }
    }

    /// <summary>Contraseña nueva, y con ella otra alta del código: también es lo que hay que hacer si se pierde el móvil.</summary>
    public (Change Result, string? Password) Renew(string name)
    {
        lock (_lock)
        {
            if (Load() is not { } b || Get(b, name) is not { } s) return (Change.NotFound, null);
            var (fresh, password) = Create(s.Name, s.IsAdmin);
            Save(With(b, fresh with { Enabled = s.Enabled }));
            return (Change.Ok, password);
        }
    }

    public Change SetAccess(string name, bool isAdmin, bool enabled) => Edit(name, s => s with { IsAdmin = isAdmin, Enabled = enabled });

    public Change Remove(string name) => Edit(name, _ => null);

    private Change Edit(string name, Func<Stored, Stored?> edit)
    {
        lock (_lock)
        {
            if (Load() is not { } b || Get(b, name) is not { } s) return Change.NotFound;
            var next = edit(s) is { } changed ? With(b, changed) : b with { Users = [.. b.Users.Where(u => u != s)] };
            // Sin nadie que administre no se podría arreglar desde la web.
            if (!next.Users.Any(u => u is { IsAdmin: true, Enabled: true })) return Change.LastAdmin;
            Save(next);
            return Change.Ok;
        }
    }

    /// <summary>Cambia la contraseña propia sin perder el código. False si la actual no es la buena o la nueva es corta.</summary>
    public bool ChangePassword(string name, string? current, string? password)
    {
        if ((password ?? "").Length < MinPassword || !IsValid(name, current)) return false;
        lock (_lock)
        {
            if (Load() is not { } b || Get(b, name) is not { } s || !Matches(s, current!)) return false;
            var fresh = Derived(s, password!);
            try { if (s.Totp is not null) fresh = fresh with { Totp = SealSecret(fresh, password!, OpenSecret(s, current!)) }; }
            catch (Exception ex) when (IsDamaged(ex)) { fresh = fresh with { Totp = null }; }
            Save(With(b, fresh));
            return true;
        }
    }

    private static (Stored, string) Create(string name, bool isAdmin)
    {
        var password = RandomNumberGenerator.GetString(Alphabet, 20);   // unos 116 bits
        return (Derived(new Stored(name, isAdmin, true, "", "", Rounds), password), password);
    }

    private static Stored Derived(Stored s, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return s with { Salt = Convert.ToBase64String(salt), Hash = Convert.ToBase64String(Derive(password, salt, Rounds)), Rounds = Rounds };
    }

    private static Book With(Book b, Stored s) =>
        b with { Users = [.. b.Users.Where(u => !u.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase)).Append(s).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)] };

    // --- Entrar ---

    /// <summary>Comprueba la contraseña y el código. La primera vez da el secreto que hay que poner en la aplicación de
    /// códigos, y no se entra ni se guarda hasta que se escribe uno bueno.</summary>
    public (SignIn Result, byte[]? NewSecret) TryEnter(string? user, string? password, string? code)
    {
        if (!IsValid(user, password)) return (SignIn.Wrong, null);
        lock (_lock)
        {
            // Otra vez dentro del cerrojo: puede haber cambiado mientras se derivaba.
            if (Load() is not { } b || Get(b, user) is not { Enabled: true } s || !Matches(s, password!)) return (SignIn.Wrong, null);
            var now = _clock.GetUtcNow();
            byte[] secret;
            if (s.Totp is null)
            {
                foreach (var old in _setups.Where(p => p.Value.Until < now).ToList()) _setups.Remove(old.Key);
                if (!_setups.TryGetValue(s.Salt, out var pending))
                    _setups[s.Salt] = pending = (RandomNumberGenerator.GetBytes(Totp.SecretSize), now + SetupLifetime);
                secret = pending.Secret;
                if (string.IsNullOrWhiteSpace(code)) return (SignIn.NeedsSetup, secret);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(code)) return (SignIn.NeedsCode, null);
                try { secret = OpenSecret(s, password!); }
                catch (Exception ex) when (IsDamaged(ex)) { return (SignIn.WrongCode, null); }
            }
            if (Totp.Match(secret, code, now, s.LastStep) is not { } step) return (SignIn.WrongCode, null);
            if (s.Totp is null) { s = s with { Totp = SealSecret(s, password!, secret) }; _setups.Remove(s.Salt); }
            Save(With(b, s with { LastStep = step }));
            return (SignIn.Ok, null);
        }
    }

    public bool IsValid(string? user, string? password)
    {
        var s = Get(Load(), user);
        // Se deriva siempre: lo que tarda no dice si ese usuario existe.
        return Matches(s ?? new Stored("", false, false, Convert.ToBase64String(new byte[16]), "", Rounds), password ?? "") && s is { Enabled: true };
    }

    private static bool Matches(Stored s, string password) =>
        CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(s.Salt), s.Rounds), Convert.FromBase64String(s.Hash));

    // --- Cifrado y fichero ---

    private static byte[] SecretKey(Stored s, string password) =>
        Derive(password, [.. Convert.FromBase64String(s.Salt), .. "totp"u8], s.Rounds)[..32];

    private static string SealSecret(Stored s, string password, byte[] secret)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12), sealedText = new byte[secret.Length], tag = new byte[16];
        using var aes = new AesGcm(SecretKey(s, password), 16);
        aes.Encrypt(nonce, secret, sealedText, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. sealedText]);
    }

    private static byte[] OpenSecret(Stored s, string password)
    {
        var all = Convert.FromBase64String(s.Totp!);
        var secret = new byte[Math.Max(0, all.Length - 28)];
        using var aes = new AesGcm(SecretKey(s, password), 16);
        aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), secret);
        return secret;
    }

    private static bool IsDamaged(Exception ex) => ex is CryptographicException or FormatException or ArgumentException;

    private static byte[] Derive(string password, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA512, HashSize);

    private void Save(Book b)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(b));
        File.Move(temp, path, overwrite: true);
    }

    // Un fichero dañado no deja entrar a nadie: se arregla creando otra contraseña de admin.
    private Book? Load()
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var b = json.RootElement.TryGetProperty(nameof(Book.Users), out _) ? json.Deserialize<Book>()
                // El fichero de cuando solo había «admin»: conserva contraseña y código, y los programas de entonces siguen entrando.
                : json.Deserialize<Stored>() is { } only ? new Book([only with { Name = Admin, IsAdmin = true, Enabled = true }], SharedAccount: true) : null;
            return b?.Users?.All(s => s is { Name: not null, Salt: not null, Hash: not null, Rounds: > 0 }) == true ? b : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    // --- Lo que ve quien entra ---

    /// <summary>El segundo paso para la web y los programas: solo falta el código o, la primera vez, también ponerlo.</summary>
    public static LoginStep StepFor(byte[]? secret, string user, string host)
    {
        if (secret is null) return new LoginStep();
        var text = Totp.ToBase32(secret);
        var uri = $"otpauth://totp/RemoteSoc:{Uri.EscapeDataString($"{user}@{host}")}?secret={text}&issuer=RemoteSoc";
        using var qr = new QRCoder.QRCodeGenerator().CreateQrCode(uri, QRCoder.QRCodeGenerator.ECCLevel.M);
        return new LoginStep(text, uri, [.. qr.ModuleMatrix.Select(row => string.Concat(row.Cast<bool>().Select(on => on ? '1' : '0')))]);
    }
}

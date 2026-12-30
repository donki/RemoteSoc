# RemoteSoc

Acceso y control remoto con servidor propio: se ve y se maneja otro equipo desde Windows o desde Android,
sin pasar por servidores de terceros. El repositorio tiene el servidor de señalización y API
(`src/RemoteSocServer`), el relay nativo (`src/RemoteSocRelay`), el cliente de Windows (`client-windows`:
gestor, que controla, y remoto, que se deja controlar) y el cliente de Android (`client-android`).
Cambios en [CHANGELOG.md](CHANGELOG.md).

## Dónde conseguirla

En las [releases de este repositorio](https://github.com/donki/RemoteSoc/releases/latest): servidor y programas para Windows en
el `.zip`, y el `.apk` para Android. Todavía no está en Google Play ni en Microsoft Store.

## Instalar

1. **Servidor** (un Windows que esté siempre encendido): descomprimir `server\` y ejecutar
   `install-service.ps1` como administrador. Crea dos servicios automáticos, abre el cortafuegos y la primera
   vez genera las claves; al acabar escribe lo que hay que poner en los clientes. Volver a ejecutarlo
   actualiza y conserva claves, certificado y puertos. Con `-ApiPort` y `-RelayPort` se eligen otros puertos.
2. **Router o cortafuegos**: redirigir al servidor dos puertos TCP, el de la API (21114) y el del relay (21117).
3. **Clientes**: en Ajustes, la dirección del servidor, la clave de acceso y la huella del certificado. La
   dirección admite varias separadas por «;» (la de la VPN y la de Internet), por orden de preferencia: se usa la
   primera que contesta y se vuelve a las anteriores en cuanto contestan. En Android se puede pegar la
   configuración entera.

Los clientes se actualizan solos: miran primero lo que el servidor tenga en `updates\` y, si no hay nada nuevo, la última
release de este repositorio. Solo instalan paquetes con la firma de publicación.

## Web de gestión

En `https://<servidor>:<puerto de la API>/`, con tu usuario: equipos conectados, grupos, usuarios, ver la
contraseña de un equipo, exportarlas todas y controlar un equipo desde el navegador (imagen, ratón, teclado y portapapeles; sin
archivos ni túneles). El navegador avisará de que el certificado es autofirmado: su huella es la que escribe `install-service.ps1`.

- La contraseña de `admin` es aleatoria. La crea `install-service.ps1` la primera vez y se enseña solo entonces. Para poner otra:
  `RemoteSocServer.exe --new-web-password`, como administrador.
- **Usuarios**: `admin` da de alta a los demás en «Usuarios» y les entrega la contraseña, que solo se enseña una vez. Todos ven y
  controlan todos los equipos; los administradores gestionan además los usuarios. Los mismos usuarios valen en los gestores de
  Windows y Android.
- Siempre se pide además un código de un solo uso (TOTP). La primera vez que se entra se pone la clave en una aplicación de códigos:
  conviene hacerlo enseguida, porque lo pone quien entra primero. Si alguien pierde el móvil, se le da otra contraseña y vuelve
  a ponerlo.
- Con esa contraseña creada, la web contesta también a Internet. En `remotesoc-server-config.json`,
  `"Web": { "LocalOnly": true }` la deja en la red local y la VPN, y `"Enabled": false` la apaga. Un servidor que se
  actualiza desde una versión anterior no se abre a Internet hasta que se crea la contraseña.
- Se puede usar en español o en inglés; «Acerca de» lleva la guía, las novedades y los textos legales.
- Se pueden exportar las contraseñas de los equipos y la dirección, la clave de acceso y la huella del servidor. Lo exportado sale cifrado de una de
  estas dos formas, y se importa con el botón de la llave del gestor o de Android (que también traen las contraseñas
  directamente del servidor):
  - **Para un solo dispositivo** (ECDH P-256 y AES-256-GCM): en él, botón de la llave, «Copiar el código de este dispositivo», y se
    pega en la web. El código es una clave pública, no hace falta ocultarlo; la privada no sale del dispositivo. El fichero va
    firmado con el certificado del servidor.
  - **Con una frase** de al menos 10 caracteres (Argon2id y AES-256-GCM), para varios dispositivos.

## Controlar un equipo sin sesión iniciada

En el menú del icono del remoto, «Funcionar también sin sesión iniciada» (pide permiso de administrador), o
`RemoteSocRemoto.exe --install-service`; con `--quiet` no enseña avisos. Crea el servicio `RemoteSocAgent`, en
`Archivos de programa\RemoteSoc Connection`, que enseña siempre la consola del equipo. Los archivos que recibe quedan en
su carpeta `Recibidos`. Se quita desde las aplicaciones de Windows o con `--uninstall-service`.

## Túneles

Como los de SSH: se elige un equipo, un puerto de aquí y un destino de la red de allí (`192.168.1.20:3389`), y se usa
`127.0.0.1:<puerto>`. No hay VPN ni adaptadores de red. El equipo por el que se pasa tiene que permitirlos en Ajustes
(de fábrica, no). Para que salga por el propio servidor, sin nadie con la sesión iniciada, se pone en su
`appsettings.json` `"Gateway": { "Enabled": true, "Alias": "…", "Password": "…" }`. Solo en Windows.

## Configuración en la nube

El botón de la nube guarda y recupera los ajustes en el Google Drive o el OneDrive del usuario, en la carpeta privada
de la aplicación (no ve nada más). Sale cifrada (Argon2id y AES-256-GCM) con una frase que no se guarda en
ningún sitio: sin ella no se recupera. Los identificadores OAuth van en `oauth.local.props` (ver `oauth.props`). Solo en
Windows.

## Seguridad

- Todo va cifrado: la API por HTTPS y cada sesión con su propio TLS de extremo a extremo entre los dos equipos (el
  relay solo ve bytes cifrados). Se comprueba la huella de los dos certificados.
- Excepción: al controlar desde la web, quien habla con el equipo es el servidor, así que la imagen pasa por él descifrada.
- Para ver y controlar equipos hacen falta el usuario, la contraseña y un código de un solo uso, en la web y en los programas; en
  estos, además, la clave de acceso del servidor y la contraseña de conexión del equipo. Quien entra puede ver las contraseñas
  de los equipos, que el servidor tiene solo en memoria mientras están conectados.
- De cada usuario el servidor guarda la contraseña derivada (PBKDF2-SHA512) y el secreto de los códigos cifrado con ella. La
  sesión de la web caduca a las 12 horas sin uso, a los siete días o al reiniciar el servidor.
- Los programas recuerdan el dispositivo: solo se entra la primera vez. Deja de valer al cerrar la sesión, al cambiar la contraseña,
  al desactivar al usuario o al quitarle la confianza en la web, en «Usuarios» o «Mi cuenta». El servidor guarda la huella
  (SHA-256) de cada sesión, no la sesión.
- La cuenta de `Api:User` no pide código: solo sirve para publicar versiones y renovar la contraseña de `admin`. Mientras esté
  marcada «Programas sin actualizar» en «Usuarios», también deja entrar a los programas anteriores a la 2026.12.30.2.
- Un equipo que solo se deja controlar se registra con la clave de acceso, sin usuario: puede no haber nadie delante.
- Tras varios intentos con claves o códigos malos, el servidor deja de contestar cinco minutos.
- Las claves se guardan cifradas con la cuenta de Windows. Los servicios del servidor corren con una cuenta sin
  privilegios. El del remoto necesita la del sistema para llegar a la pantalla de inicio de sesión: es opcional, no enseña
  ventanas manejables y todo lo suyo está en una carpeta donde solo escribe un administrador.
- Los paquetes publicados no llevan claves ni direcciones.

## Preparar los paquetes

```
pwsh packaging/build-dist.ps1                                   # paquetes sin claves, para publicar
pwsh packaging/build-dist.ps1 -PrivateConfig C:\ruta\claves.json # listos para un servidor concreto: NO publicar
pwsh packaging/publish-update.ps1 -Config claves.json -SigningKey firma.pem   # publica lo compilado en el servidor
```

Para una release: `pwsh packaging/make-release.ps1 -SigningKey firma.pem` deja en `build\release` los paquetes y el
`update.json` que leen los clientes.

La clave pública de la firma está en `src/RemoteSoc.Protocol/PackageSignature.cs`; la privada, nunca en el repositorio.

## Pruebas

A 2026-12-30: **293 pruebas**, todas correctas (290 en una pasada normal; tres necesitan el relay compilado y corren
con `REMOTESOC_E2E_RELAY=1`). El banco tarda **unos 13 s**
(`dotnet test --no-build`; 12 s con cobertura).

- Cobertura sobre toda la app: **59,3 %** (3831 de 6465 líneas ejecutables de C#). Falta sobre todo el
  cliente Android (no corre fuera de Android) y la parte del visor y del remoto que necesita una sesión
  de vídeo viva.
- Las ventanas WinForms se prueban de verdad en un hilo STA: la del gestor contra el servidor en
  proceso, los diálogos, el cromo, el arranque con Windows, el aviso de errores, el portapapeles y
  el actualizador. Lo que va a Windows o a la red pasa por `UiHooks` (dobles en las pruebas): ni
  red de verdad, ni avisos que bloqueen, ni registro ni portapapeles de quien trabaja.

**Cómo se cuenta «toda la app»** (`tools/cobertura.ps1`, General §8.6): con la **medida común**
de todas las apps, `Mobile/Shared/cobertura-app.py` (desde el 2026-12-06). Solo código ejecutable:
todos los `.cs` del repositorio salvo `obj/`, `bin/`, generados y el proyecto de pruebas; lo que el
banco compila cuenta lo que marca coverlet, sin excluir `CompilerGeneratedAttribute`; lo que no
compila (el cliente Android) se estima con las mismas reglas y entra sin cubrir.

```
dotnet build RemoteSoc.slnx -m:1 -nodeReuse:false -p:UseSharedCompilation=false
dotnet test RemoteSoc.slnx --no-build

# Cobertura
pwsh tools/cobertura.ps1             # pruebas + cobertura de toda la app + tiempo
pwsh tools/cobertura.ps1 --detalle   # y la cifra de cada fichero
```

## Code signing policy

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).
The application is in process: until it is approved, the Windows executables are not signed.

- Committer, reviewer and approver: [donki](https://github.com/donki). Every release is approved by hand.
- Only executables built from this repository by its [GitHub Actions workflow](.github/workflows/build.yml) are signed.

## Privacy policy

Full text, in Spanish and English: [PRIVACY.md](PRIVACY.md).

RemoteSoc has no telemetry, ads or accounts, and its authors receive no data. The programs only talk to:

- the RemoteSoc server that the user installs and configures (computer name, alias, group, address and connection password, the
  last one kept in memory only) and, through it, the computer being controlled;
- GitHub, to look for new versions, when the server has none;
- Google Drive or OneDrive, only if the user chooses to store the settings there, encrypted with a passphrase.

The program on the controlled computer shows in its window how many sessions are open; the optional service has no window. To remove the programs, delete
their folder; the service is removed from Windows Settings, Apps.

## License

[MIT](LICENSE). Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

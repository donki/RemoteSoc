# RemoteSoc

Acceso y control remoto con servidor propio: se ve y se maneja otro equipo desde Windows o desde Android,
sin pasar por servidores de terceros. El repositorio tiene el servidor de señalización y API
(`src/RemoteSocServer`), el relay nativo (`src/RemoteSocRelay`), el cliente de Windows (`client-windows`:
gestor, que controla, y remoto, que se deja controlar) y el cliente de Android (`client-android`).
Cambios en [CHANGELOG.md](CHANGELOG.md); paquetes en las releases del repositorio.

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

Los clientes se actualizan solos con lo que el servidor tenga en `updates\`.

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
- Hacen falta tres cosas para controlar un equipo: la clave de acceso del servidor, el usuario de gestión y la
  contraseña de conexión del equipo. Tras varios intentos con claves malas, el servidor deja de contestar cinco minutos.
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

La clave pública de la firma está en `src/RemoteSoc.Protocol/PackageSignature.cs`; la privada, nunca en el repositorio.

## Pruebas

A 2026-12-29: **237 pruebas**, todas correctas (235 en una pasada normal; dos necesitan el relay compilado y corren
con `REMOTESOC_E2E_RELAY=1`: el paso de bytes y una sesión completa con imagen). El banco tarda **unos 6 s**
(`dotnet test --no-build`; 12 s con cobertura).

- Cobertura sobre toda la app: **57,9 %** (2328 de 4018 líneas ejecutables de C#). Falta sobre todo el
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
